using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace HostFollow;

/// <summary>
/// Makes clients pick the same room as the host.
///
/// Vanilla flow when entering a map point (RunManager.EnterMapPointInternal):
///   StartSync() -> every peer sends its player data -> host, once it has all of them, sends SyncRngMessage
///   -> WaitForSync() completes -> RollRoomTypeFor() (unknown-room odds + RNG) -> CreateRoom() pulls the next
///   encounter/event from the current act's RoomSet.
/// Vanilla only syncs RNG and the shared relic bag there. The act RoomSets (generated locally at run start),
/// unknown-room odds and seen events are never synced, so if anything made them differ (e.g. a different mod
/// load order), clients meet different monsters and the run eventually diverges.
///
/// Fix: right before the host sends SyncRngMessage, it sends ZzzHostFollowRoomSyncMessage with those values on
/// the same reliable channel. A client is already inside the sync window at that point (the host only sends once
/// it has every client's StartSync data), and the room is created only after WaitForSync, so overwriting here is
/// safe and takes effect for the very room being entered.
/// </summary>
internal static class RoomSync
{
    private static INetGameService? _clientNet;

    private static RunState? _clientRunState;

    private static readonly AccessTools.FieldRef<RunState, HashSet<ModelId>> VisitedEventIds =
        AccessTools.FieldRefAccess<RunState, HashSet<ModelId>>("_visitedEventIds");

    // ---------------------------------------------------------------- host

    public static void HostSend(INetGameService net, RunLobby lobby, RunState state)
    {
        if (!HfSettings.RoomSyncAsHost || net is not INetHostGameService host)
        {
            return;
        }
        ZzzHostFollowRoomSyncMessage? msg = null;
        ZzzHostFollowSyncMarkersMessage? markers = null;
        foreach (ulong peer in lobby.PlayerIds)
        {
            PeerVersionInfo? info = host.GetVersionInfoForPeer(peer);
            if (peer == net.NetId || !PeerCaps.HasHostFollow(info))
            {
                continue;
            }
            msg ??= Build(state);
            net.SendMessage(msg.Value, peer);
            Version? v = PeerCaps.HostFollowVersion(info);
            if (v != null && v >= MarkersMinVersion)
            {
                markers ??= BuildMarkers();
                net.SendMessage(markers.Value, peer);
            }
        }
    }

    /// <summary>First HostFollow version that understands <see cref="ZzzHostFollowSyncMarkersMessage"/>.</summary>
    private static readonly Version MarkersMinVersion = new Version(1, 0, 4);

    private static ZzzHostFollowSyncMarkersMessage BuildMarkers()
    {
        return new ZzzHostFollowSyncMarkersMessage
        {
            rewardIds = RunManager.Instance.RewardsSetSynchronizer.GetNextRewardIds().ToList(),
            choiceIds = RunManager.Instance.PlayerChoiceSynchronizer.ChoiceIds.ToList()
        };
    }

    private static ZzzHostFollowRoomSyncMessage Build(RunState state)
    {
        return new ZzzHostFollowRoomSyncMessage
        {
            currentActIndex = state.CurrentActIndex,
            actRooms = state.Acts.Select(a => a.GetRoomsDebug().ToSave()).ToList(),
            odds = state.Odds.ToSerializable(),
            visitedEvents = state.VisitedEventIds.Select(id => id.Category + "|" + id.Entry).ToList()
        };
    }

    // ---------------------------------------------------------------- client

    public static void Attach(INetGameService net, RunState state)
    {
        Detach();
        if (net.Type != NetGameType.Client)
        {
            return;
        }
        _clientNet = net;
        _clientRunState = state;
        net.RegisterMessageHandler<ZzzHostFollowRoomSyncMessage>(OnRoomSync);
        net.RegisterMessageHandler<ZzzHostFollowSyncMarkersMessage>(OnMarkers);
    }

    public static void Detach()
    {
        _clientNet?.UnregisterMessageHandler<ZzzHostFollowRoomSyncMessage>(OnRoomSync);
        _clientNet?.UnregisterMessageHandler<ZzzHostFollowSyncMarkersMessage>(OnMarkers);
        _clientNet = null;
        _clientRunState = null;
    }

    private static readonly MethodInfo? GetRewardStateForPlayer =
        AccessTools.Method(typeof(RewardsSetSynchronizer), "GetRewardStateForPlayer");

    private static void OnMarkers(ZzzHostFollowSyncMarkersMessage msg, ulong senderId)
    {
        RunState? state = _clientRunState;
        if (state == null || !HfSettings.RoomSyncAsClient)
        {
            return;
        }
        try
        {
            List<string> fixes = new List<string>();
            RewardsSetSynchronizer rewards = RunManager.Instance.RewardsSetSynchronizer;
            List<int> localRewards = rewards.GetNextRewardIds().ToList();
            if (!localRewards.SequenceEqual(msg.rewardIds))
            {
                // Make sure a reward state exists for every player slot the host reports, then fast-forward.
                if (GetRewardStateForPlayer != null)
                {
                    foreach (Player p in state.Players.Take(msg.rewardIds.Count))
                    {
                        GetRewardStateForPlayer.Invoke(rewards, new object[] { p });
                    }
                }
                int n = Math.Min(msg.rewardIds.Count, rewards.GetNextRewardIds().Count());
                rewards.FastForwardRewardIds(msg.rewardIds.Take(n).ToList());
                fixes.Add($"reward IDs [{string.Join(",", localRewards)}] -> [{string.Join(",", msg.rewardIds)}]");
            }
            PlayerChoiceSynchronizer choices = RunManager.Instance.PlayerChoiceSynchronizer;
            List<uint> localChoices = choices.ChoiceIds.ToList();
            if (!localChoices.SequenceEqual(msg.choiceIds))
            {
                choices.FastForwardChoiceIds(msg.choiceIds.ToList());
                fixes.Add($"choice IDs [{string.Join(",", localChoices)}] -> [{string.Join(",", msg.choiceIds)}]");
            }
            if (fixes.Count > 0)
            {
                HfLog.Warn("Sync counters differed from host before entering room; now following host: " + string.Join("; ", fixes));
            }
        }
        catch (Exception e)
        {
            HfLog.Error("Failed to apply host sync counters: " + e);
        }
    }

    private static void OnRoomSync(ZzzHostFollowRoomSyncMessage msg, ulong senderId)
    {
        RunState? state = _clientRunState;
        if (state == null)
        {
            return;
        }
        try
        {
            Apply(state, msg);
        }
        catch (Exception e)
        {
            HfLog.Error("Failed to apply host room sync: " + e);
        }
    }

    private static void Apply(RunState state, ZzzHostFollowRoomSyncMessage msg)
    {
        if (!HfSettings.RoomSyncAsClient)
        {
            return;
        }
        List<string> fixes = new List<string>();

        if (msg.currentActIndex != state.CurrentActIndex)
        {
            HfLog.Warn($"Host is in act {msg.currentActIndex}, we are in act {state.CurrentActIndex}.");
        }

        int acts = Math.Min(state.Acts.Count, msg.actRooms.Count);
        if (state.Acts.Count != msg.actRooms.Count)
        {
            HfLog.Warn($"Act count differs: host {msg.actRooms.Count}, local {state.Acts.Count}.");
        }
        for (int i = 0; i < acts; i++)
        {
            ActModel act = state.Acts[i];
            SerializableRoomSet local = act.GetRoomsDebug().ToSave();
            SerializableRoomSet hostRooms = msg.actRooms[i];
            string diff = Diff(local, hostRooms);
            if (diff.Length == 0)
            {
                continue;
            }
            act.SetRooms(RoomSet.FromSave(hostRooms));
            fixes.Add($"act {i}: {diff}");
        }

        UnknownMapPointOdds odds = state.Odds.UnknownMapPoint;
        SerializableRunOddsSet h = msg.odds;
        if (!Near(odds.MonsterOdds, h.UnknownMapPointMonsterOddsValue) || !Near(odds.EliteOdds, h.UnknownMapPointEliteOddsValue)
            || !Near(odds.TreasureOdds, h.UnknownMapPointTreasureOddsValue) || !Near(odds.ShopOdds, h.UnknownMapPointShopOddsValue))
        {
            fixes.Add($"unknown-room odds M/E/T/S {odds.MonsterOdds}/{odds.EliteOdds}/{odds.TreasureOdds}/{odds.ShopOdds} -> "
                      + $"{h.UnknownMapPointMonsterOddsValue}/{h.UnknownMapPointEliteOddsValue}/{h.UnknownMapPointTreasureOddsValue}/{h.UnknownMapPointShopOddsValue}");
            odds.MonsterOdds = h.UnknownMapPointMonsterOddsValue;
            odds.EliteOdds = h.UnknownMapPointEliteOddsValue;
            odds.TreasureOdds = h.UnknownMapPointTreasureOddsValue;
            odds.ShopOdds = h.UnknownMapPointShopOddsValue;
        }

        HashSet<ModelId> hostVisited = new HashSet<ModelId>();
        foreach (string s in msg.visitedEvents)
        {
            int bar = s.IndexOf('|');
            if (bar > 0)
            {
                hostVisited.Add(new ModelId(s.Substring(0, bar), s.Substring(bar + 1)));
            }
        }
        HashSet<ModelId> visited = VisitedEventIds(state);
        if (!visited.SetEquals(hostVisited))
        {
            fixes.Add($"seen events (+{hostVisited.Except(visited).Count()} / -{visited.Except(hostVisited).Count()})");
            visited.Clear();
            visited.UnionWith(hostVisited);
        }

        if (fixes.Count > 0 && !HfSettings.DetailedLog)
        {
            HfLog.Warn($"State differed from host before entering room; now following host ({fixes.Count} item(s)).");
        }
        else if (fixes.Count > 0)
        {
            HfLog.Warn("State differed from host before entering room; now following host:\n  " + string.Join("\n  ", fixes));
        }
    }

    private static bool Near(float a, float b) => Math.Abs(a - b) < 1e-4f;

    private static string Diff(SerializableRoomSet a, SerializableRoomSet b)
    {
        List<string> parts = new List<string>();
        if (!SameIds(a.NormalEncounterIds, b.NormalEncounterIds) || a.NormalEncountersVisited != b.NormalEncountersVisited)
        {
            parts.Add($"normal [{Ids(a.NormalEncounterIds)}]@{a.NormalEncountersVisited} -> [{Ids(b.NormalEncounterIds)}]@{b.NormalEncountersVisited}");
        }
        if (!SameIds(a.EliteEncounterIds, b.EliteEncounterIds) || a.EliteEncountersVisited != b.EliteEncountersVisited)
        {
            parts.Add($"elite [{Ids(a.EliteEncounterIds)}]@{a.EliteEncountersVisited} -> [{Ids(b.EliteEncounterIds)}]@{b.EliteEncountersVisited}");
        }
        if (!SameIds(a.EventIds, b.EventIds) || a.EventsVisited != b.EventsVisited)
        {
            parts.Add($"events [{Ids(a.EventIds)}]@{a.EventsVisited} -> [{Ids(b.EventIds)}]@{b.EventsVisited}");
        }
        if (a.BossId != b.BossId || a.SecondBossId != b.SecondBossId || a.BossEncountersVisited != b.BossEncountersVisited)
        {
            parts.Add($"boss {a.BossId?.Entry}/{a.SecondBossId?.Entry}@{a.BossEncountersVisited} -> {b.BossId?.Entry}/{b.SecondBossId?.Entry}@{b.BossEncountersVisited}");
        }
        if (a.AncientId != b.AncientId)
        {
            parts.Add($"ancient {a.AncientId?.Entry} -> {b.AncientId?.Entry}");
        }
        return string.Join("; ", parts);
    }

    private static bool SameIds(List<ModelId>? a, List<ModelId>? b)
    {
        return (a ?? new List<ModelId>()).SequenceEqual(b ?? new List<ModelId>());
    }

    private static string Ids(List<ModelId>? ids) => ids == null ? "" : string.Join(",", ids.Select(i => i.Entry));
}

// ==================================================================== patches

[HarmonyPatch(typeof(CombatStateSynchronizer), MethodType.Constructor, typeof(INetGameService), typeof(RunLobby), typeof(RunState))]
internal static class SynchronizerCtorPatch
{
    private static void Postfix(INetGameService netService, RunState runState)
    {
        try
        {
            RoomSync.Attach(netService, runState);
        }
        catch (Exception e)
        {
            HfLog.Error("Attach failed: " + e);
        }
    }
}

[HarmonyPatch(typeof(CombatStateSynchronizer), nameof(CombatStateSynchronizer.Dispose))]
internal static class SynchronizerDisposePatch
{
    private static void Postfix()
    {
        RoomSync.Detach();
    }
}

/// <summary>
/// Host: send our room sync right before vanilla sends SyncRngMessage (same condition, same call), so it is
/// delivered first on the reliable channel.
/// </summary>
[HarmonyPatch(typeof(CombatStateSynchronizer), "CheckSyncCompleted")]
internal static class SynchronizerCheckPatch
{
    private static readonly AccessTools.FieldRef<CombatStateSynchronizer, TaskCompletionSource?> Tcs =
        AccessTools.FieldRefAccess<CombatStateSynchronizer, TaskCompletionSource?>("_syncCompletionSource");

    private static readonly AccessTools.FieldRef<CombatStateSynchronizer, INetGameService> Net =
        AccessTools.FieldRefAccess<CombatStateSynchronizer, INetGameService>("_netService");

    private static readonly AccessTools.FieldRef<CombatStateSynchronizer, RunLobby?> Lobby =
        AccessTools.FieldRefAccess<CombatStateSynchronizer, RunLobby?>("_runLobby");

    private static readonly AccessTools.FieldRef<CombatStateSynchronizer, RunState> State =
        AccessTools.FieldRefAccess<CombatStateSynchronizer, RunState>("_runState");

    private static readonly AccessTools.FieldRef<CombatStateSynchronizer, Dictionary<ulong, SerializablePlayer>> SyncData =
        AccessTools.FieldRefAccess<CombatStateSynchronizer, Dictionary<ulong, SerializablePlayer>>("_syncData");

    private static readonly AccessTools.FieldRef<CombatStateSynchronizer, bool> HasSentRng =
        AccessTools.FieldRefAccess<CombatStateSynchronizer, bool>("_hasSentRngSet");

    private static void Prefix(CombatStateSynchronizer __instance)
    {
        try
        {
            INetGameService net = Net(__instance);
            RunLobby? lobby = Lobby(__instance);
            if (Tcs(__instance) == null || net.Type != NetGameType.Host || HasSentRng(__instance) || __instance.IsDisabled || lobby == null)
            {
                return;
            }
            Dictionary<ulong, SerializablePlayer> data = SyncData(__instance);
            foreach (ulong id in lobby.PlayerIds)
            {
                if (!data.ContainsKey(id))
                {
                    return;
                }
            }
            RoomSync.HostSend(net, lobby, State(__instance));
        }
        catch (Exception e)
        {
            HfLog.Error("Host room sync failed: " + e);
        }
    }
}
