using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;

namespace HostFollow;

/// <summary>
/// Lets us show literal text through the game's own popups: a LocString whose table is
/// <see cref="RawTable"/> renders its key verbatim.
/// </summary>
internal static class Ui
{
    public const string RawTable = "HOSTFOLLOW_RAW";

    public static LocString Raw(string text) => new LocString(RawTable, text);

    public static bool IsChinese()
    {
        try
        {
            string lang = LocManager.Instance?.Language ?? "";
            return lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase) || lang.StartsWith("zhs", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    public static string T(string zh, string en) => IsChinese() ? zh : en;

    public static async Task<bool> Confirm(string header, string body, string yes, string? no)
    {
        NGenericPopup? popup = NGenericPopup.Create();
        if (popup == null || NModalContainer.Instance == null)
        {
            return false;
        }
        NModalContainer.Instance.Add(popup);
        return await popup.WaitForConfirmation(Raw(body), Raw(header), no == null ? null : Raw(no), Raw(yes));
    }
}

[HarmonyPatch(typeof(LocString), nameof(LocString.GetFormattedText))]
internal static class LocStringFormattedPatch
{
    private static bool Prefix(LocString __instance, ref string __result)
    {
        if (__instance.LocTable != Ui.RawTable)
        {
            return true;
        }
        __result = __instance.LocEntryKey;
        return false;
    }
}

[HarmonyPatch(typeof(LocString), nameof(LocString.GetRawText))]
internal static class LocStringRawPatch
{
    private static bool Prefix(LocString __instance, ref string __result)
    {
        if (__instance.LocTable != Ui.RawTable)
        {
            return true;
        }
        __result = __instance.LocEntryKey;
        return false;
    }
}

internal static class PeerCaps
{
    /// <summary>True if the peer's handshake lists HostFollow among its mods.</summary>
    public static bool HasHostFollow(PeerVersionInfo? info)
    {
        if (info == null)
        {
            return false;
        }
        return Contains(info.Value.otherMods) || Contains(info.Value.gameplayAffectingMods);
    }

    /// <summary>HostFollow version a peer advertises in its handshake ("HostFollow-1.0.3"), or null.</summary>
    public static Version? HostFollowVersion(PeerVersionInfo? info)
    {
        if (info == null)
        {
            return null;
        }
        IEnumerable<string> all = (info.Value.otherMods ?? new List<string>()).Concat(info.Value.gameplayAffectingMods ?? new List<string>());
        foreach (string key in all)
        {
            if (key.StartsWith(ModEntry.ModId + "-", StringComparison.Ordinal))
            {
                string v = key.Substring(ModEntry.ModId.Length + 1).TrimStart('v', 'V');
                int dash = v.IndexOfAny(new[] { '-', '+' });
                if (dash >= 0)
                {
                    v = v.Substring(0, dash);
                }
                return Version.TryParse(v, out Version? parsed) ? parsed : null;
            }
        }
        return null;
    }

    private static bool Contains(List<string>? list)
    {
        if (list == null)
        {
            return false;
        }
        foreach (string key in list)
        {
            if (key.StartsWith(ModEntry.ModId + "-", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}
