using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Connection;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Saves;

namespace HostFollow;

/// <summary>
/// Follows the host's mod load order.
///
/// Load order is fixed at startup (ModManager sorts by settings.save "mod_list", dependencies first), so it
/// cannot change while the game runs. When we join a host we compare orders; if they differ we rewrite
/// mod_list to the host's order and offer a restart that rejoins the same host automatically.
///
/// Host order comes from two places:
///  1. Vanilla handshake (always available): host's gameplay mods in load order + host's other mods in load
///     order (two separate lists, so the interleaving between them is unknown).
///  2. ZzzHostFollowModOrderMessage (only when the host also runs HostFollow): the full exact order.
/// </summary>
internal static class ModOrderSync
{
    private const string JoinArg = "--hostfollow-join=";

    private const double FallbackDelaySeconds = 2.5;

    private static int _joinGeneration;

    private static bool _fullOrderReceived;

    private static List<string>? _hostGameplay;

    private static List<string>? _hostOther;

    private static IClientConnectionInitializer? _lastInitializer;

    private static string? _lastPromptSignature;

    private static bool _promptOpen;

    public static bool PromptOpen => _promptOpen;

    private static bool _autoJoinConsumed;

    private static bool _settingsChangedThisSession;

    // ---------------------------------------------------------------- host side

    public static void SendFullOrderTo(INetGameService net, ulong peerId)
    {
        List<Mod> mods = ModManager.GetLoadedMods().ToList();
        ZzzHostFollowModOrderMessage msg = new ZzzHostFollowModOrderMessage
        {
            ids = mods.Select(m => m.manifest?.id ?? "").ToList(),
            versions = mods.Select(m => m.manifest?.version ?? "").ToList()
        };
        net.SendMessage(msg, peerId);
        HfLog.Info($"Sent full mod order ({msg.ids.Count} mods) to peer {peerId}");
    }

    // ---------------------------------------------------------------- client side

    public static void OnJoinFlowCreated(IClientConnectionInitializer initializer)
    {
        _lastInitializer = initializer;
    }

    public static void OnHostHandshake(ulong hostId, PeerVersionInfo info)
    {
        if (!HfSettings.FollowHostModOrder)
        {
            return;
        }
        int gen = ++_joinGeneration;
        _fullOrderReceived = false;
        _hostGameplay = info.gameplayAffectingMods?.Select(ParseId).ToList() ?? new List<string>();
        _hostOther = info.otherMods?.Select(ParseId).ToList() ?? new List<string>();
        bool hostHasUs = PeerCaps.HasHostFollow(info);
        HfLog.Info($"Host {hostId} handshake: {_hostGameplay.Count} gameplay mods, {_hostOther.Count} other mods, host runs HostFollow: {hostHasUs}");

        if (!hostHasUs)
        {
            EvaluateFromVanilla();
            return;
        }
        // Give the host a moment to send the exact order; fall back to the vanilla lists otherwise.
        if (Engine.GetMainLoop() is SceneTree tree)
        {
            tree.CreateTimer(FallbackDelaySeconds).Timeout += () =>
            {
                if (gen == _joinGeneration && !_fullOrderReceived)
                {
                    HfLog.Warn("Host runs HostFollow but its full order did not arrive; using handshake lists.");
                    EvaluateFromVanilla();
                }
            };
        }
        else
        {
            EvaluateFromVanilla();
        }
    }

    public static void OnFullOrderMessage(ZzzHostFollowModOrderMessage msg, ulong senderId)
    {
        _fullOrderReceived = true;
        HfLog.Info($"Received host's full mod order: {string.Join(", ", msg.ids)}");
        Evaluate(msg.ids, msg.ids, exact: true);
    }

    private static void EvaluateFromVanilla()
    {
        List<string> gameplay = _hostGameplay ?? new List<string>();
        List<string> other = _hostOther ?? new List<string>();
        Evaluate(gameplay.Concat(other).ToList(), null, exact: false);
    }

    /// <param name="desired">Order we want to load in (host's order).</param>
    /// <param name="exactHostOrder">Host's exact full order when known, else null.</param>
    private static void Evaluate(List<string> desired, List<string>? exactHostOrder, bool exact)
    {
        List<string> local = ModManager.GetLoadedMods().Select(m => m.manifest?.id ?? "").ToList();
        HashSet<string> localSet = new HashSet<string>(local);

        bool differs;
        if (exact)
        {
            differs = !SameRelativeOrder(exactHostOrder!, local);
        }
        else
        {
            // Only relative order inside each vanilla list is known.
            differs = !SameRelativeOrder(_hostGameplay ?? new List<string>(), local)
                      || !SameRelativeOrder(_hostOther ?? new List<string>(), local);
        }

        List<string> missingLocally = desired.Where(id => !localSet.Contains(id)).Distinct().ToList();
        if (!differs)
        {
            HfLog.Info("Mod load order matches the host" + (exact ? " (exact)." : " (per handshake lists)."));
            if (missingLocally.Count > 0)
            {
                HfLog.Warn("Host has mods you don't: " + string.Join(", ", missingLocally));
            }
            return;
        }

        string signature = string.Join(">", desired);
        HfLog.Warn($"Mod load order differs from host.\n  host : {string.Join(", ", desired)}\n  local: {string.Join(", ", local)}");

        bool changed = ApplyOrderToSettings(desired);
        if (changed)
        {
            _settingsChangedThisSession = true;
        }
        else if (!_settingsChangedThisSession)
        {
            // settings.save already holds this order and it is what we loaded with, so a restart would not help:
            // a dependency declared by one of your mods forces a different order.
            HfLog.Warn("Load order can't be matched: your mods' declared dependencies force a different order. Check that mod versions match the host's.");
            return;
        }
        if (_promptOpen || signature == _lastPromptSignature)
        {
            return;
        }
        _lastPromptSignature = signature;
        if (!HfSettings.PromptRestart)
        {
            HfLog.Warn("Load order rewritten to match the host; it takes effect the next time the game starts (restart prompt disabled in settings).");
            return;
        }
        TaskHelper.RunSafely(PromptRestart(desired, local, missingLocally, exact));
    }

    /// <summary>True if the ids that appear in both lists appear in the same order.</summary>
    private static bool SameRelativeOrder(List<string> host, List<string> local)
    {
        HashSet<string> hostSet = new HashSet<string>(host);
        HashSet<string> localSet = new HashSet<string>(local);
        List<string> a = host.Where(localSet.Contains).Distinct().ToList();
        List<string> b = local.Where(hostSet.Contains).Distinct().ToList();
        return a.SequenceEqual(b);
    }

    /// <summary>Reorders settings.save mod_list so host mods come first in host order. Returns true if it changed.</summary>
    private static bool ApplyOrderToSettings(List<string> desired)
    {
        SettingsSave settingsSave = SaveManager.Instance.SettingsSave;
        ModSettings modSettings = settingsSave.ModSettings ??= new ModSettings();
        List<SettingsSaveMod> old = modSettings.ModList ?? new List<SettingsSaveMod>();

        List<SettingsSaveMod> reordered = new List<SettingsSaveMod>(old.Count);
        HashSet<SettingsSaveMod> used = new HashSet<SettingsSaveMod>();
        foreach (string id in desired.Distinct())
        {
            foreach (SettingsSaveMod entry in old)
            {
                if (entry.Id == id && used.Add(entry))
                {
                    reordered.Add(entry);
                }
            }
        }
        foreach (SettingsSaveMod entry in old)
        {
            if (used.Add(entry))
            {
                reordered.Add(entry);
            }
        }

        if (reordered.Select(e => e.Id + "/" + e.Source).SequenceEqual(old.Select(e => e.Id + "/" + e.Source)))
        {
            return false;
        }
        modSettings.ModList = reordered;
        SaveManager.Instance.SaveSettings();
        HfLog.Info("Wrote host order to settings.save: " + string.Join(", ", reordered.Select(e => e.Id)));
        return true;
    }

    private static async Task PromptRestart(List<string> host, List<string> local, List<string> missing, bool exact)
    {
        _promptOpen = true;
        try
        {
            StringBuilder body = new StringBuilder();
            body.AppendLine(Ui.T("你的 Mod 加载顺序与主机不同，这会导致联机时怪物/事件不一致或状态分歧。",
                "Your mod load order differs from the host's. This causes different monsters/events and state divergence."));
            body.AppendLine(Ui.T("已自动把加载顺序改成与主机一致，重启游戏后生效。", "Your load order was rewritten to match the host. It takes effect after a restart."));
            body.AppendLine();
            body.AppendLine(Ui.T("主机顺序：", "Host order: ") + string.Join(" > ", host.Take(12)) + (host.Count > 12 ? " ..." : ""));
            body.AppendLine(Ui.T("本地顺序：", "Your order: ") + string.Join(" > ", local.Take(12)) + (local.Count > 12 ? " ..." : ""));
            if (!exact)
            {
                body.AppendLine(Ui.T("（主机未安装 HostFollow，仅按握手信息对齐）", "(Host doesn't run HostFollow; aligned from handshake data only)"));
            }
            if (missing.Count > 0)
            {
                body.AppendLine(Ui.T("主机有而你没有的 Mod：", "Mods the host has that you don't: ") + string.Join(", ", missing));
            }

            bool canRejoin = BuildRejoinArgs() != null;
            string yes = canRejoin ? Ui.T("重启并重新加入", "Restart & rejoin") : Ui.T("立即重启", "Restart now");
            bool ok = await Ui.Confirm(Ui.T("Mod 顺序与主机不同", "Mod order differs from host"), body.ToString(), yes, Ui.T("稍后", "Later"));
            if (ok)
            {
                Restart();
            }
        }
        finally
        {
            _promptOpen = false;
        }
    }

    /// <summary>Command-line args that make the next launch rejoin the same host, or null if unknown.</summary>
    private static List<string>? BuildRejoinArgs()
    {
        if (_lastInitializer is not SteamClientConnectionInitializer steam)
        {
            return null;
        }
        Traverse t = Traverse.Create(steam);
        ulong? lobby = t.Field("_lobbySteamId").GetValue<ulong?>();
        ulong? player = t.Field("_playerSteamId").GetValue<ulong?>();
        if (player.HasValue)
        {
            return new List<string> { JoinArg + player.Value };
        }
        if (lobby.HasValue)
        {
            return new List<string> { "+connect_lobby", lobby.Value.ToString() };
        }
        return null;
    }

    private static void Restart()
    {
        List<string> args = new List<string>();
        string[] current = OS.GetCmdlineArgs();
        for (int i = 0; i < current.Length; i++)
        {
            string a = current[i];
            if (a.StartsWith(JoinArg, StringComparison.Ordinal))
            {
                continue;
            }
            if (a == "+connect_lobby")
            {
                i++;
                continue;
            }
            args.Add(a);
        }
        args.AddRange(BuildRejoinArgs() ?? new List<string>());

        string exe = OS.GetExecutablePath();
        HfLog.Info($"Restarting: {exe} {string.Join(" ", args)}");
        // Works on Windows, Linux (native and Proton) and macOS (exe is SlayTheSpire2.app/Contents/MacOS/...).
        // The child inherits Steam's environment (SteamAppId etc.), so Steamworks initialises normally.
        int pid = -1;
        try
        {
            pid = OS.CreateProcess(exe, args.ToArray());
        }
        catch (Exception e)
        {
            HfLog.Warn("CreateProcess threw: " + e.Message);
        }
        if (pid <= 0)
        {
            // Fallback: let Steam start the game. Steam asks the user to confirm launch arguments.
            string url = "steam://run/2868840//" + Uri.EscapeDataString(string.Join(" ", BuildRejoinArgs() ?? new List<string>())) + "/";
            HfLog.Warn($"Direct relaunch failed on {OS.GetName()}; launching through Steam: {url}");
            if (OS.ShellOpen(url) != Error.Ok)
            {
                HfLog.Error("Failed to restart the game; please restart manually.");
                return;
            }
        }
        NGame.Instance?.Quit();
    }

    // ---------------------------------------------------------------- auto rejoin after restart

    public static void OnMainMenuReady(NMainMenu menu)
    {
        if (_autoJoinConsumed)
        {
            return;
        }
        string? arg = OS.GetCmdlineArgs().FirstOrDefault(a => a.StartsWith(JoinArg, StringComparison.Ordinal));
        if (arg == null || !ulong.TryParse(arg.Substring(JoinArg.Length), out ulong hostId))
        {
            return;
        }
        _autoJoinConsumed = true;
        TaskHelper.RunSafely(AutoJoin(menu, hostId));
    }

    private static async Task AutoJoin(NMainMenu menu, ulong hostId)
    {
        SceneTree tree = menu.GetTree();
        for (int i = 0; i < 30; i++)
        {
            await menu.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        if (!GodotObject.IsInstanceValid(menu))
        {
            return;
        }
        HfLog.Info($"Auto-rejoining host {hostId} after restart");
        await menu.JoinGame(SteamClientConnectionInitializer.FromPlayer(hostId));
    }

    private static string ParseId(string key)
    {
        int dash = key.LastIndexOf('-');
        return dash > 0 ? key.Substring(0, dash) : key;
    }
}

// ==================================================================== patches

[HarmonyPatch(typeof(HandshakeManager), "TryReadHandshakeMessage")]
internal static class HandshakeReadPatch
{
    private static void Postfix(HandshakeManager __instance, ulong senderId, HandshakeResult __result)
    {
        try
        {
            IHandshakeHandler? handler = Traverse.Create(__instance).Field("_handler").GetValue<IHandshakeHandler>();
            if (handler == null || handler.Type != NetGameType.Client || __result.remoteVersionInfo == null)
            {
                return;
            }
            ModOrderSync.OnHostHandshake(senderId, __result.remoteVersionInfo.Value);
        }
        catch (Exception e)
        {
            HfLog.Error("Handshake hook failed: " + e);
        }
    }
}

[HarmonyPatch(typeof(NetClientGameService), MethodType.Constructor, typeof(PeerVersionInfo))]
internal static class ClientServiceCtorPatch
{
    private static void Postfix(NetClientGameService __instance)
    {
        __instance.RegisterMessageHandler<ZzzHostFollowModOrderMessage>(ModOrderSync.OnFullOrderMessage);
    }
}

[HarmonyPatch(typeof(NetHostGameService), nameof(NetHostGameService.HandshakeSucceeded))]
internal static class HostHandshakeSucceededPatch
{
    private static void Postfix(NetHostGameService __instance, ulong senderId, PeerVersionInfo versionInfo)
    {
        try
        {
            if (PeerCaps.HasHostFollow(versionInfo))
            {
                ModOrderSync.SendFullOrderTo(__instance, senderId);
            }
        }
        catch (Exception e)
        {
            HfLog.Error("Failed to send mod order: " + e);
        }
    }
}

[HarmonyPatch(typeof(JoinFlow), MethodType.Constructor, typeof(INetClientGameService), typeof(IClientConnectionInitializer))]
internal static class JoinFlowCtorPatch
{
    private static void Postfix(IClientConnectionInitializer initializer)
    {
        ModOrderSync.OnJoinFlowCreated(initializer);
    }
}

[HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
internal static class MainMenuReadyPatch
{
    private static void Postfix(NMainMenu __instance)
    {
        try
        {
            ModOrderSync.OnMainMenuReady(__instance);
        }
        catch (Exception e)
        {
            HfLog.Error("Auto-rejoin failed: " + e);
        }
    }
}
