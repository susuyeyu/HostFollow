using System;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Runs;

namespace HostFollow;

/// <summary>
/// Compatibility fix for RitsuLib's developer tools in multiplayer.
///
/// RitsuLib runs every debug command (defeat all enemies, change HP, add cards, ...) as a GameAction of type
/// "Any", so it executes as soon as it arrives, even during the enemy turn. The enemy turn plays out on each
/// machine on its own clock, so the command lands at a different point of the enemy turn on the host and on the
/// client (seen in a log: the host killed the enemies mid enemy turn, the client only after its enemy turn had
/// already ended) and the next checksum diverges.
///
/// Fix: if a debug command starts executing while combat is outside the player turn, wait until the player turn
/// begins (or combat ends) and run it then. The action executor runs one action at a time, so nothing else can
/// execute in between, and both machines apply the command at the same point. Both players need this fix.
/// </summary>
internal static class RitsuDebugTimingFix
{
    private const string ProtocolTypeName = "STS2RitsuLib.Diagnostics.DebugTools.RitsuDebugActionProtocol";

    private static MethodInfo? _original;

    private static bool _applied;

    [ThreadStatic]
    private static bool _passThrough;

    public static void TryApply(Harmony harmony)
    {
        if (_applied)
        {
            return;
        }
        Type? protocol = AccessTools.TypeByName(ProtocolTypeName);
        if (protocol == null)
        {
            return;
        }
        _applied = true;
        try
        {
            _original = AccessTools.Method(protocol, "ExecuteManagedActionAsync");
            if (_original == null || _original.GetParameters().Length != 1 || _original.ReturnType != typeof(Task))
            {
                HfLog.Warn("RitsuLib debug-tools API changed; debug command timing fix not applied.");
                return;
            }
            harmony.Patch(_original, prefix: new HarmonyMethod(typeof(RitsuDebugTimingFix), nameof(Prefix)));
            HfLog.Info("RitsuLib debug command timing fix active (combat debug commands wait for the player turn).");
        }
        catch (Exception e)
        {
            HfLog.Error("Failed to apply RitsuLib debug command timing fix: " + e);
        }
    }

    private static bool Prefix(object[] __args, ref Task __result)
    {
        if (_passThrough || !OutsidePlayerTurn())
        {
            return true;
        }
        __result = RunWhenPlayerTurn(__args[0]);
        return false;
    }

    private static bool OutsidePlayerTurn()
    {
        ActionSynchronizerCombatState? state = RunManager.Instance?.ActionQueueSynchronizer?.CombatState;
        return state != null && state != ActionSynchronizerCombatState.NotInCombat && state != ActionSynchronizerCombatState.PlayPhase;
    }

    private static async Task RunWhenPlayerTurn(object managedContext)
    {
        string actionId = DescribeAction(managedContext);
        HfLog.Info($"Debug command '{actionId}' arrived outside the player turn; running it when the player turn starts.");
        SceneTree? tree = Engine.GetMainLoop() as SceneTree;
        while (tree != null && OutsidePlayerTurn())
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        Task inner;
        _passThrough = true;
        try
        {
            inner = (Task)_original!.Invoke(null, new[] { managedContext })!;
        }
        finally
        {
            _passThrough = false;
        }
        await inner;
    }

    private static string DescribeAction(object managedContext)
    {
        try
        {
            object? message = managedContext.GetType().GetProperty("Message")?.GetValue(managedContext);
            return message?.GetType().GetProperty("ActionId")?.GetValue(message) as string ?? "?";
        }
        catch
        {
            return "?";
        }
    }
}
