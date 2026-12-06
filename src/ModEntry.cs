using System;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace HostFollow;

[ModInitializer(nameof(Init))]
public static class ModEntry
{
    public const string ModId = "HostFollow";

    private static bool _initialized;

    internal static Harmony? Harmony { get; private set; }

    public static void Init()
    {
        if (_initialized)
        {
            return;
        }
        _initialized = true;
        try
        {
            Harmony = new Harmony("hostfollow.sts2");
            Harmony.PatchAll(typeof(ModEntry).Assembly);
            PokemonBeginRunFix.TryApply();
            RitsuDebugTimingFix.TryApply(Harmony);
            HfLog.Info("Loaded. Mod-order follow + per-room host sync active.");
            BaseLibBridge.TryRegister();
        }
        catch (Exception e)
        {
            Log.Error($"[HostFollow] Failed to apply patches: {e}");
        }
    }
}

internal static class HfLog
{
    public static void Info(string msg) => Log.Info("[HostFollow] " + msg);

    public static void Warn(string msg) => Log.Warn("[HostFollow] " + msg);

    public static void Error(string msg) => Log.Error("[HostFollow] " + msg);
}
