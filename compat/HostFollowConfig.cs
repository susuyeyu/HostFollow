using BaseLib.Config;

namespace HostFollow.BaseLibCompat;

/// <summary>
/// BaseLib reads the public static properties below, saves them to mod_configs/HostFollowBaseLibCompat.cfg
/// and builds the settings page. Each property forwards to <see cref="HfSettings"/>, which the mod reads.
/// Labels and hover text come from HostFollow's Settings.cs (settings_ui keys "HOSTFOLLOW-...").
/// </summary>
[ConfigHoverTipsByDefault]
public sealed class HostFollowConfig : SimpleModConfig
{
    [ConfigSection("OrderSection")]
    public static bool FollowHostModOrder
    {
        get => HfSettings.FollowHostModOrder;
        set => HfSettings.FollowHostModOrder = value;
    }

    public static bool PromptRestart
    {
        get => HfSettings.PromptRestart;
        set => HfSettings.PromptRestart = value;
    }

    [ConfigSection("RoomSyncSection")]
    public static bool RoomSyncAsHost
    {
        get => HfSettings.RoomSyncAsHost;
        set => HfSettings.RoomSyncAsHost = value;
    }

    public static bool RoomSyncAsClient
    {
        get => HfSettings.RoomSyncAsClient;
        set => HfSettings.RoomSyncAsClient = value;
    }

    [ConfigSection("ModSettingsSection")]
    public static bool SendModSettings
    {
        get => HfSettings.SendModSettings;
        set => HfSettings.SendModSettings = value;
    }

    public static bool AskSyncModSettings
    {
        get => HfSettings.AskSyncModSettings;
        set => HfSettings.AskSyncModSettings = value;
    }

    [ConfigSection("LogSection")]
    public static bool DetailedLog
    {
        get => HfSettings.DetailedLog;
        set => HfSettings.DetailedLog = value;
    }
}

public static class CompatEntry
{
    public static void Register()
    {
        ModConfigRegistry.Register(ModEntry.ModId, new HostFollowConfig());
    }
}
