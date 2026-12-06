using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;

namespace HostFollow;

/// <summary>
/// Runtime switches. Defaults apply when BaseLib is not installed; with BaseLib they are shown and saved in
/// BaseLib's mod config screen (see compat/HostFollowConfig.cs, which forwards its properties here).
/// </summary>
public static class HfSettings
{
    public static bool FollowHostModOrder { get; set; } = true;

    public static bool PromptRestart { get; set; } = true;

    public static bool RoomSyncAsHost { get; set; } = true;

    public static bool RoomSyncAsClient { get; set; } = true;

    public static bool SendModSettings { get; set; } = true;

    public static bool AskSyncModSettings { get; set; } = true;

    public static bool DetailedLog { get; set; } = true;
}

/// <summary>
/// Labels for BaseLib's config screen. BaseLib looks them up in the "settings_ui" table under
/// "HOSTFOLLOW-&lt;SLUG&gt;.title" / ".hover.desc"; we answer those keys from code so no PCK is needed.
/// </summary>
internal static class SettingsText
{
    private const string Prefix = "HOSTFOLLOW-";

    private static Dictionary<string, (string zh, string en)>? _entries;

    private static Dictionary<string, (string zh, string en)> Entries => _entries ??= Build();

    private static Dictionary<string, (string zh, string en)> Build()
    {
        Dictionary<string, (string, string)> d = new Dictionary<string, (string, string)>
        {
            ["HOSTFOLLOW.mod_title"] = ("Host Follow（跟随主机）", "Host Follow")
        };
        void Add(string name, string zh, string en, string? zhTip = null, string? enTip = null)
        {
            string slug = StringHelper.Slugify(name);
            d[Prefix + slug + ".title"] = (zh, en);
            if (zhTip != null)
            {
                d[Prefix + slug + ".hover.desc"] = (zhTip, enTip ?? zhTip);
            }
        }
        Add("OrderSection", "Mod 加载顺序", "Mod load order");
        Add(nameof(HfSettings.FollowHostModOrder), "跟随主机的 Mod 加载顺序", "Follow the host's mod load order",
            "加入主机时对比双方的 Mod 加载顺序，不同时把你的顺序改成和主机一致（重启游戏后生效）。",
            "On join, compare load orders and rewrite yours to match the host (takes effect after a restart).");
        Add(nameof(HfSettings.PromptRestart), "顺序不同时弹窗提示重启", "Ask to restart when order differs",
            "开启：弹窗提供“重启并重新加入”。关闭：只改写顺序并写日志，下次启动游戏时生效。",
            "On: show a \"Restart & rejoin\" popup. Off: only rewrite the order and log it; applies next launch.");
        Add("RoomSyncSection", "房间同步", "Room sync");
        Add(nameof(HfSettings.RoomSyncAsHost), "当主机时：发送房间数据", "As host: send room data",
            "每进一个房间前，把每一幕的战斗/事件/Boss/先古之民列表、问号房概率和已见过的事件发给装了本 Mod 的客户端。",
            "Before every room, send act encounter/event/boss/ancient lists, unknown-room odds and seen events to clients running this mod.");
        Add(nameof(HfSettings.RoomSyncAsClient), "当客户端时：采用主机数据", "As client: adopt host data",
            "收到主机的房间数据后，用它覆盖本地数据，保证和主机进入同一个房间、遇到同样的怪物。",
            "Overwrite local data with the host's so you enter the same room and meet the same monsters.");
        Add("ModSettingsSection", "Mod 设置同步", "Mod settings sync");
        Add(nameof(HfSettings.SendModSettings), "当主机时：发送 Mod 设置", "As host: send mod settings",
            "有人加入时，把 mod_configs 和 ModConfig 文件夹里的 Mod 设置发给装了本 Mod 的客户端（不含 BaseLib 自身的界面设置）。",
            "When someone joins, send the mod settings in mod_configs and ModConfig to clients running this mod (BaseLib's own UI settings excluded).");
        Add(nameof(HfSettings.AskSyncModSettings), "当客户端时：设置不同时提示同步", "As client: offer to sync when different",
            "加入房间时如果主机的 Mod 设置和你的不同，弹窗让你选择要不要同步。同步前会备份你原来的设置。",
            "When joining, if the host's mod settings differ from yours, ask whether to adopt them. Your files are backed up first.");
        Add("LogSection", "日志", "Logging");
        Add(nameof(HfSettings.DetailedLog), "记录详细的纠正信息", "Log correction details",
            "在游戏日志里记录哪些数据和主机不同、被改成了什么（搜索 [HostFollow]）。",
            "Write what differed from the host and what it was changed to into the game log (search [HostFollow]).");
        return d;
    }

    public static bool TryGet(string table, string key, out string text)
    {
        text = "";
        if (table != "settings_ui" || !key.StartsWith("HOSTFOLLOW", StringComparison.Ordinal))
        {
            return false;
        }
        if (!Entries.TryGetValue(key, out (string zh, string en) entry))
        {
            return false;
        }
        text = Ui.IsChinese() ? entry.zh : entry.en;
        return true;
    }
}

[HarmonyPatch(typeof(LocString), nameof(LocString.Exists), typeof(string), typeof(string))]
internal static class LocStringExistsPatch
{
    private static bool Prefix(string table, string key, ref bool __result)
    {
        if (!SettingsText.TryGet(table, key, out _))
        {
            return true;
        }
        __result = true;
        return false;
    }
}

[HarmonyPatch(typeof(LocString), nameof(LocString.GetFormattedText))]
internal static class SettingsFormattedPatch
{
    private static bool Prefix(LocString __instance, ref string __result)
    {
        if (!SettingsText.TryGet(__instance.LocTable, __instance.LocEntryKey, out string text))
        {
            return true;
        }
        __result = text;
        return false;
    }
}

[HarmonyPatch(typeof(LocString), nameof(LocString.GetRawText))]
internal static class SettingsRawPatch
{
    private static bool Prefix(LocString __instance, ref string __result)
    {
        if (!SettingsText.TryGet(__instance.LocTable, __instance.LocEntryKey, out string text))
        {
            return true;
        }
        __result = text;
        return false;
    }
}

/// <summary>
/// Optional BaseLib integration. The config class lives in HostFollow.BaseLibCompat.dll so that HostFollow.dll
/// never references BaseLib and still loads for players who don't have it.
/// </summary>
internal static class BaseLibBridge
{
    private const string CompatFile = "HostFollow.BaseLibCompat.dll";

    private static bool _done;

    public static void TryRegister()
    {
        if (_done)
        {
            return;
        }
        if (!ModManager.GetLoadedMods().Any(m => m.manifest?.id == "BaseLib"))
        {
            return;
        }
        _done = true;
        try
        {
            Assembly self = typeof(ModEntry).Assembly;
            string? dir = Path.GetDirectoryName(self.Location);
            string path = Path.Combine(dir ?? "", CompatFile);
            if (!File.Exists(path))
            {
                HfLog.Warn($"BaseLib found but {CompatFile} is missing; settings page unavailable.");
                return;
            }
            AssemblyLoadContext alc = AssemblyLoadContext.GetLoadContext(self) ?? AssemblyLoadContext.Default;
            Assembly compat = alc.LoadFromAssemblyPath(path);
            compat.GetType("HostFollow.BaseLibCompat.CompatEntry")?.GetMethod("Register")?.Invoke(null, null);
            HfLog.Info("Settings page registered with BaseLib.");
        }
        catch (Exception e)
        {
            HfLog.Error("Failed to register BaseLib settings page: " + e);
        }
    }
}

/// <summary>If BaseLib loaded after us, register once every mod is initialised (first main menu).</summary>
[HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
[HarmonyPriority(Priority.First)]
internal static class MainMenuBaseLibPatch
{
    private static void Prefix()
    {
        BaseLibBridge.TryRegister();
        PokemonBeginRunFix.TryApply();
        if (ModEntry.Harmony != null)
        {
            RitsuDebugTimingFix.TryApply(ModEntry.Harmony);
        }
    }
}
