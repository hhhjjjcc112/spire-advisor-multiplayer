using System;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Connection;

namespace SpireAdvisor.Game;

/// <summary>
/// Test-only FastMP helper: override the hard-coded loopback ENet port (33771) so several independent
/// host + three-client groups can run in parallel. Inactive unless SPIRE_ADVISOR_FASTMP_GAME_PORT is set
/// to a valid port; normal and single-group FastMP launches keep the game's default behavior.
/// </summary>
public static class FastMpPortOverride
{
    public const int DefaultPort = 33771;

    public static void Init(Harmony harmony)
    {
        string raw = (Environment.GetEnvironmentVariable("SPIRE_ADVISOR_FASTMP_GAME_PORT") ?? "").Trim();
        if (raw.Length == 0)
        {
            return;
        }
        if (!int.TryParse(raw, out int port) || port < 1024 || port > 65535)
        {
            throw new InvalidOperationException($"invalid SPIRE_ADVISOR_FASTMP_GAME_PORT '{raw}'");
        }
        if (port == DefaultPort)
        {
            return;
        }
        _overridePort = port;
        MethodInfo host = AccessTools.Method(typeof(NetHostGameService), nameof(NetHostGameService.StartENetHost), new[] { typeof(ushort), typeof(int) });
        ConstructorInfo? joinCtor = AccessTools.Constructor(typeof(ENetClientConnectionInitializer), new[] { typeof(ulong), typeof(string), typeof(ushort) });
        FieldInfo? portField = AccessTools.Field(typeof(ENetClientConnectionInitializer), "_port");
        if (host == null || joinCtor == null || portField == null)
        {
            throw new InvalidOperationException($"missing FastMP network members (host={host != null}, joinCtor={joinCtor != null}, portField={portField != null})");
        }
        harmony.Patch(host, prefix: new HarmonyMethod(typeof(FastMpPortOverride), nameof(HostPortPrefix)));
        harmony.Patch(joinCtor, postfix: new HarmonyMethod(typeof(FastMpPortOverride), nameof(JoinPortPostfix)));
        _joinPortField = portField;
        Log.Info($"fastmp game-port override active: {port} (host+join)");
    }

    private static int _overridePort = DefaultPort;
    private static FieldInfo? _joinPortField;

    public static int GetPort() => _overridePort;

    private static void HostPortPrefix(ref ushort port)
    {
        port = (ushort)_overridePort;
    }

    private static void JoinPortPostfix(ENetClientConnectionInitializer __instance)
    {
        _joinPortField?.SetValue(__instance, (ushort)_overridePort);
    }
}
