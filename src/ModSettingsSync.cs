using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;

namespace HostFollow;

/// <summary>
/// Host -> client mod settings sync. The host sends its mod settings files right after the handshake; if the
/// client's differ, the client is asked whether to adopt the host's. Covered files:
///   &lt;user data&gt;/mod_configs/*.cfg   (BaseLib-based mods; reloaded live after syncing)
///   &lt;user data&gt;/ModConfig/*.json    (mods using the "ModConfig" settings mod; may need a restart)
/// Personal UI files are skipped (BaseLib.cfg window/log layout, HostFollow's own switches, "_*" files).
/// Local files are backed up to &lt;user data&gt;/hostfollow_backup/&lt;time&gt;/ before being overwritten.
/// </summary>
internal static class ModSettingsSync
{
    private const int MaxFileBytes = 64 * 1024;

    private const int MaxTotalBytes = 512 * 1024;

    /// <summary>First HostFollow version that understands <see cref="ZzzHostFollowSettingsMessage"/>.</summary>
    private static readonly Version MinPeerVersion = new Version(1, 0, 3);

    private static readonly (string dir, string pattern)[] Sources =
    {
        ("mod_configs", "*.cfg"),
        ("ModConfig", "*.json")
    };

    private static readonly HashSet<string> Skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "mod_configs/BaseLib.cfg",
        "mod_configs/HostFollow.cfg"
    };

    private static string _lastPromptSignature = "";

    private static bool _promptOpen;

    private static string DataDir => OS.GetUserDataDir();

    // ---------------------------------------------------------------- host side

    public static void SendTo(INetGameService net, ulong peerId, PeerVersionInfo info)
    {
        if (!HfSettings.SendModSettings)
        {
            return;
        }
        Version? peer = PeerCaps.HostFollowVersion(info);
        if (peer == null || peer < MinPeerVersion)
        {
            return;
        }
        List<(string name, string text)> files = Collect();
        ZzzHostFollowSettingsMessage msg = new ZzzHostFollowSettingsMessage
        {
            names = files.Select(f => f.name).ToList(),
            contents = files.Select(f => f.text).ToList()
        };
        net.SendMessage(msg, peerId);
        HfLog.Info($"Sent {files.Count} mod settings file(s) to peer {peerId}: {string.Join(", ", msg.names)}");
    }

    private static List<(string name, string text)> Collect()
    {
        List<(string, string)> result = new List<(string, string)>();
        int total = 0;
        foreach ((string dir, string pattern) in Sources)
        {
            string full = Path.Combine(DataDir, dir);
            if (!Directory.Exists(full))
            {
                continue;
            }
            foreach (string path in Directory.GetFiles(full, pattern).OrderBy(p => p, StringComparer.Ordinal))
            {
                string name = dir + "/" + Path.GetFileName(path);
                if (IsSkipped(name))
                {
                    continue;
                }
                try
                {
                    FileInfo fi = new FileInfo(path);
                    if (fi.Length > MaxFileBytes || total + fi.Length > MaxTotalBytes)
                    {
                        HfLog.Warn($"Not sending {name}: too large ({fi.Length} bytes).");
                        continue;
                    }
                    string text = File.ReadAllText(path, Encoding.UTF8);
                    total += (int)fi.Length;
                    result.Add((name, text));
                }
                catch (Exception e)
                {
                    HfLog.Warn($"Couldn't read {name}: {e.Message}");
                }
            }
        }
        return result;
    }

    private static bool IsSkipped(string name)
    {
        return Skipped.Contains(name) || Path.GetFileName(name).StartsWith("_", StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- client side

    public static void OnSettingsMessage(ZzzHostFollowSettingsMessage msg, ulong senderId)
    {
        try
        {
            if (!HfSettings.AskSyncModSettings)
            {
                return;
            }
            HashSet<string> loadedIds = new HashSet<string>(
                ModManager.GetLoadedMods().Select(m => m.manifest?.id ?? "").Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            List<(string name, string text)> changes = new List<(string, string)>();
            for (int i = 0; i < msg.names.Count && i < msg.contents.Count; i++)
            {
                string name = msg.names[i];
                if (!IsSafeName(name) || IsSkipped(name))
                {
                    continue;
                }
                string path = LocalPath(name);
                if (File.Exists(path))
                {
                    string local = File.ReadAllText(path, Encoding.UTF8);
                    if (Normalize(local) != Normalize(msg.contents[i]))
                    {
                        changes.Add((name, msg.contents[i]));
                    }
                }
                else if (loadedIds.Contains(Path.GetFileNameWithoutExtension(name)))
                {
                    // We run this mod but haven't saved settings yet: adopting the host's file is safe.
                    changes.Add((name, msg.contents[i]));
                }
            }
            if (changes.Count == 0)
            {
                HfLog.Info($"Mod settings match the host ({msg.names.Count} file(s) checked).");
                return;
            }
            string signature = string.Join("|", changes.Select(c => c.name + ":" + c.text.GetHashCode()));
            if (_promptOpen || signature == _lastPromptSignature)
            {
                return;
            }
            _lastPromptSignature = signature;
            HfLog.Info("Mod settings differ from the host: " + string.Join(", ", changes.Select(c => c.name)));
            TaskHelper.RunSafely(Prompt(changes));
        }
        catch (Exception e)
        {
            HfLog.Error("Failed to handle host mod settings: " + e);
        }
    }

    private static async Task Prompt(List<(string name, string text)> changes)
    {
        _promptOpen = true;
        try
        {
            // Don't stack on top of the load-order prompt; if that one restarts the game we'll ask after rejoining.
            SceneTree? tree = Engine.GetMainLoop() as SceneTree;
            while (ModOrderSync.PromptOpen && tree != null)
            {
                await tree.ToSignal(tree.CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
            }
            List<string> mods = changes.Select(c => DisplayName(c.name)).Distinct().ToList();
            StringBuilder body = new StringBuilder();
            body.AppendLine(Ui.T("主机的 Mod 设置和你的不同：", "The host's mod settings differ from yours:"));
            body.AppendLine(string.Join("、", mods.Take(12)) + (mods.Count > 12 ? " ..." : ""));
            body.AppendLine();
            body.AppendLine(Ui.T("要改成和主机一样吗？你原来的设置会先备份到 hostfollow_backup 文件夹。",
                "Use the host's settings? Your current files are backed up to the hostfollow_backup folder first."));
            body.AppendLine(Ui.T("使用 BaseLib 设置页面的 Mod 会立即生效，其它 Mod 可能要重启游戏才生效。",
                "Mods using BaseLib's settings page update immediately; others may need a game restart."));
            bool ok = await Ui.Confirm(Ui.T("同步主机的 Mod 设置", "Sync host's mod settings"), body.ToString(),
                Ui.T("同步", "Sync"), Ui.T("不同步", "Don't sync"));
            if (ok)
            {
                Apply(changes);
            }
            else
            {
                HfLog.Info("Kept local mod settings (declined host sync).");
            }
        }
        finally
        {
            _promptOpen = false;
        }
    }

    private static void Apply(List<(string name, string text)> changes)
    {
        string backup = Path.Combine(DataDir, "hostfollow_backup", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        int written = 0;
        foreach ((string name, string text) in changes)
        {
            try
            {
                string path = LocalPath(name);
                if (File.Exists(path))
                {
                    string dest = Path.Combine(backup, name.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(path, dest, true);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text, new UTF8Encoding(false));
                written++;
            }
            catch (Exception e)
            {
                HfLog.Error($"Couldn't write {name}: {e.Message}");
            }
        }
        int reloaded = ReloadBaseLibConfigs();
        HfLog.Info($"Synced {written} mod settings file(s) from the host (backup: {backup}); reloaded {reloaded} BaseLib config(s).");
    }

    /// <summary>Reloads every BaseLib-registered config from disk (BaseLib is optional, so reflection).</summary>
    private static int ReloadBaseLibConfigs()
    {
        Type? registry = AccessTools.TypeByName("BaseLib.Config.ModConfigRegistry");
        if (registry?.GetMethod("GetAll", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null) is not System.Collections.IEnumerable all)
        {
            return 0;
        }
        int n = 0;
        foreach (object config in all)
        {
            try
            {
                config.GetType().GetMethod("Load", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)?.Invoke(config, null);
                n++;
            }
            catch (Exception e)
            {
                HfLog.Warn($"Couldn't reload {config.GetType().FullName}: {e.InnerException?.Message ?? e.Message}");
            }
        }
        return n;
    }

    private static bool IsSafeName(string name)
    {
        string[] parts = name.Split('/');
        if (parts.Length != 2 || parts[1].Length == 0 || parts[1].Contains("..") || parts[1].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }
        return Sources.Any(s => s.dir == parts[0] && parts[1].EndsWith(s.pattern.Substring(1), StringComparison.OrdinalIgnoreCase));
    }

    private static string LocalPath(string name) => Path.Combine(DataDir, name.Replace('/', Path.DirectorySeparatorChar));

    private static string Normalize(string s) => s.Replace("\r\n", "\n").Trim();

    private static string DisplayName(string name)
    {
        string file = Path.GetFileNameWithoutExtension(name);
        Mod? mod = ModManager.GetLoadedMods().FirstOrDefault(m => string.Equals(m.manifest?.id, file, StringComparison.OrdinalIgnoreCase));
        return mod?.manifest?.name is { Length: > 0 } n ? n : file;
    }
}

[HarmonyPatch(typeof(NetClientGameService), MethodType.Constructor, typeof(PeerVersionInfo))]
internal static class ClientServiceSettingsPatch
{
    private static void Postfix(NetClientGameService __instance)
    {
        __instance.RegisterMessageHandler<ZzzHostFollowSettingsMessage>(ModSettingsSync.OnSettingsMessage);
    }
}

[HarmonyPatch(typeof(NetHostGameService), nameof(NetHostGameService.HandshakeSucceeded))]
internal static class HostHandshakeSettingsPatch
{
    private static void Postfix(NetHostGameService __instance, ulong senderId, PeerVersionInfo versionInfo)
    {
        try
        {
            ModSettingsSync.SendTo(__instance, senderId, versionInfo);
        }
        catch (Exception e)
        {
            HfLog.Error("Failed to send mod settings: " + e);
        }
    }
}
