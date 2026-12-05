using System.Collections.Generic;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace HostFollow;

// Net message type IDs are assigned by sorting all message types; types from non-gameplay mods go to
// the end, then sort by name. The "Zzz" prefix keeps these after every other mod's messages so that
// peers without this mod keep identical IDs for everything else. These messages are only ever sent
// to peers that advertise HostFollow in their handshake.

/// <summary>Host -> client, right after the handshake: the host's full mod load order.</summary>
public struct ZzzHostFollowModOrderMessage : INetMessage, IPacketSerializable
{
    public List<string> ids;

    public List<string> versions;

    public bool ShouldBroadcast => false;

    public NetTransferMode Mode => NetTransferMode.Reliable;

    public LogLevel LogLevel => LogLevel.Info;

    public bool ShouldBuffer => false;

    public void Serialize(PacketWriter writer)
    {
        writer.WriteInt(ids.Count);
        for (int i = 0; i < ids.Count; i++)
        {
            writer.WriteString(ids[i]);
            writer.WriteString(versions[i]);
        }
    }

    public void Deserialize(PacketReader reader)
    {
        int n = reader.ReadInt();
        ids = new List<string>(n);
        versions = new List<string>(n);
        for (int i = 0; i < n; i++)
        {
            ids.Add(reader.ReadString());
            versions.Add(reader.ReadString());
        }
    }
}

/// <summary>
/// Host -> client, during the vanilla pre-room sync barrier (sent just before SyncRngMessage):
/// everything a client needs to pick the same room/encounter/event as the host.
/// </summary>
public struct ZzzHostFollowRoomSyncMessage : INetMessage, IPacketSerializable
{
    public int currentActIndex;

    public List<SerializableRoomSet> actRooms;

    public SerializableRunOddsSet odds;

    /// <summary>Visited event ids as "CATEGORY|ENTRY".</summary>
    public List<string> visitedEvents;

    public bool ShouldBroadcast => false;

    public NetTransferMode Mode => NetTransferMode.Reliable;

    public LogLevel LogLevel => LogLevel.Debug;

    public bool ShouldBuffer => true;

    public void Serialize(PacketWriter writer)
    {
        writer.WriteInt(currentActIndex);
        writer.WriteInt(actRooms.Count);
        foreach (SerializableRoomSet rooms in actRooms)
        {
            writer.Write(rooms);
        }
        writer.Write(odds);
        writer.WriteInt(visitedEvents.Count);
        foreach (string e in visitedEvents)
        {
            writer.WriteString(e);
        }
    }

    public void Deserialize(PacketReader reader)
    {
        currentActIndex = reader.ReadInt();
        int n = reader.ReadInt();
        actRooms = new List<SerializableRoomSet>(n);
        for (int i = 0; i < n; i++)
        {
            actRooms.Add(reader.Read<SerializableRoomSet>());
        }
        odds = reader.Read<SerializableRunOddsSet>();
        int m = reader.ReadInt();
        visitedEvents = new List<string>(m);
        for (int i = 0; i < m; i++)
        {
            visitedEvents.Add(reader.ReadString());
        }
    }
}

/// <summary>
/// Host -> client, right after the handshake: the host's mod settings files (relative name + text).
/// Its full name sorts after the other HostFollow messages, so adding it kept their IDs unchanged.
/// </summary>
public struct ZzzHostFollowSettingsMessage : INetMessage, IPacketSerializable
{
    public List<string> names;

    public List<string> contents;

    public bool ShouldBroadcast => false;

    public NetTransferMode Mode => NetTransferMode.Reliable;

    public LogLevel LogLevel => LogLevel.Info;

    public bool ShouldBuffer => false;

    public void Serialize(PacketWriter writer)
    {
        writer.WriteInt(names.Count);
        for (int i = 0; i < names.Count; i++)
        {
            writer.WriteString(names[i]);
            writer.WriteString(contents[i]);
        }
    }

    public void Deserialize(PacketReader reader)
    {
        int n = reader.ReadInt();
        names = new List<string>(n);
        contents = new List<string>(n);
        for (int i = 0; i < n; i++)
        {
            names.Add(reader.ReadString());
            contents.Add(reader.ReadString());
        }
    }
}

/// <summary>
/// Host -> client, at the same pre-room barrier as <see cref="ZzzHostFollowRoomSyncMessage"/> (sent right after it):
/// the host's next reward-set and player-choice IDs per player slot. These are part of the combat checksum; if a
/// client ever processes one reward/choice more or less than the host (e.g. after debug room jumps), the next
/// checksum fails. Full name sorts after the other HostFollow messages, so older message IDs are unchanged.
/// </summary>
public struct ZzzHostFollowSyncMarkersMessage : INetMessage, IPacketSerializable
{
    public List<int> rewardIds;

    public List<uint> choiceIds;

    public bool ShouldBroadcast => false;

    public NetTransferMode Mode => NetTransferMode.Reliable;

    public LogLevel LogLevel => LogLevel.Debug;

    public bool ShouldBuffer => true;

    public void Serialize(PacketWriter writer)
    {
        writer.WriteInt(rewardIds.Count);
        foreach (int id in rewardIds)
        {
            writer.WriteInt(id);
        }
        writer.WriteInt(choiceIds.Count);
        foreach (uint id in choiceIds)
        {
            writer.WriteUInt(id);
        }
    }

    public void Deserialize(PacketReader reader)
    {
        int n = reader.ReadInt();
        rewardIds = new List<int>(n);
        for (int i = 0; i < n; i++)
        {
            rewardIds.Add(reader.ReadInt());
        }
        int m = reader.ReadInt();
        choiceIds = new List<uint>(m);
        for (int i = 0; i < m; i++)
        {
            choiceIds.Add(reader.ReadUInt());
        }
    }
}
