using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;

namespace HostFollow;

/// <summary>
/// Compatibility fix for PokemonTrainerMod + RitsuLib on the host.
///
/// PokemonTrainerMod sends the host's run settings (difficulty, Hall of Fame, ...) from a Harmony postfix on
/// <c>LobbyBeginRunMessage.Serialize</c>. RitsuLib patches <c>NetMessageBus.SerializeMessage&lt;LobbyBeginRunMessage&gt;</c>
/// to append its own data; when that method is recompiled the JIT inlines the struct's original Serialize, so
/// PokemonTrainerMod's postfix never runs and clients start with default settings (they diverge at the first event).
///
/// Fix: register a RitsuLib message-tail entry that carries exactly what PokemonTrainerMod would have written
/// (its magic number + settings + Hall of Fame). On the client PokemonTrainerMod's reader scans the whole packet for
/// its magic number, finds it inside this entry and reads it; RitsuLib skips entries it doesn't know, so clients
/// don't need HostFollow for this. If PokemonTrainerMod's own postfix did run, its copy comes first and is the one
/// read, so the extra copy is harmless.
/// </summary>
internal static class PokemonBeginRunFix
{
    private const string SenderTypeName = "PokemonTrainerMod.PokemonTrainerModCode.Battle.HostSettings+SendWithBeginRun";

    private const string TailTypeName = "STS2RitsuLib.Networking.MessageExtensions.RitsuNetMessageTailExtensions";

    private const string TailId = "hostfollow.pokemonHostSettings";

    private static MethodInfo? _pokemonPostfix;

    private static bool _applied;

    public static void TryApply()
    {
        if (_applied)
        {
            return;
        }
        Type? sender = AccessTools.TypeByName(SenderTypeName);
        Type? tails = AccessTools.TypeByName(TailTypeName);
        if (sender == null || tails == null)
        {
            return;
        }
        _applied = true;
        try
        {
            _pokemonPostfix = AccessTools.Method(sender, "Postfix", new[] { typeof(PacketWriter) });
            MethodInfo? register = tails.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "RegisterBytes" && m.IsGenericMethodDefinition && m.GetParameters().Length == 4);
            if (_pokemonPostfix == null || register == null)
            {
                HfLog.Warn("PokemonTrainerMod/RitsuLib API changed; begin-run compatibility fix not applied.");
                return;
            }
            Func<LobbyBeginRunMessage, byte[]?> write = WritePayload;
            Action<int, ReadOnlyMemory<byte>> read = (_, _) => { };
            register.MakeGenericMethod(typeof(LobbyBeginRunMessage)).Invoke(null, new object[] { TailId, 1, write, read });
            HfLog.Info("PokemonTrainerMod + RitsuLib begin-run compatibility fix active (host settings are also sent in a RitsuLib tail).");
        }
        catch (Exception e)
        {
            HfLog.Error("Failed to apply PokemonTrainerMod compatibility fix: " + e);
        }
    }

    private static byte[]? WritePayload(LobbyBeginRunMessage _)
    {
        if (_pokemonPostfix == null)
        {
            return null;
        }
        try
        {
            PacketWriter writer = new PacketWriter();
            _pokemonPostfix.Invoke(null, new object[] { writer });
            byte[] bytes = new byte[writer.BytePosition];
            Array.Copy(writer.Buffer, bytes, bytes.Length);
            HfLog.Info($"Attached PokemonTrainerMod host settings to the run start ({bytes.Length} bytes).");
            return bytes;
        }
        catch (Exception e)
        {
            HfLog.Error("Failed to build PokemonTrainerMod host settings: " + e);
            return null;
        }
    }
}
