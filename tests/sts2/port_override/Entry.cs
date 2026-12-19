using System;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using Godot;

namespace TestEnetPort;

[ModInitializer(nameof(Init))]
public static class Entry
{
    private static ushort _port;

    public static void Init()
    {
        string[] args = System.Environment.GetCommandLineArgs();
        if (!Array.Exists(args, a => a == "--force-steam=off") ||
            !Array.Exists(args, a => a == "--headless" || a == "--windowed") ||
            System.Environment.GetEnvironmentVariable("STS2_TEST_ENET_PORT") is not string raw)
            return;

        if (!ushort.TryParse(raw, out _port) || _port < 1024)
            throw new ArgumentException("STS2_TEST_ENET_PORT must be in 1024..65535");

        var harmony = new Harmony("spireadvisor.tests.enetport");
        void Patch(string method, string prefix)
        {
            var target = AccessTools.Method(typeof(ENetConnection), method) ?? throw new MissingMethodException(method);
            if (harmony.Patch(target, prefix: new HarmonyMethod(typeof(Entry), prefix)) == null)
                throw new InvalidOperationException($"Failed to patch {method}");
        }
        Patch(nameof(ENetConnection.CreateHostBound), nameof(BindLoopback));
        Patch(nameof(ENetConnection.CreateHost), nameof(BindClient));
        Patch(nameof(ENetConnection.ConnectToHost), nameof(ConnectLocal));
        Console.WriteLine($"[TestEnetPort] loopback port={_port}");
    }

    private static void BindLoopback(ref string bindAddress, ref int bindPort)
    {
        bindAddress = "127.0.0.1";
        if (bindPort == 33771) bindPort = _port;
    }

    // The client also opens a UDP socket. Use an ephemeral port on the loopback adapter.
    private static bool BindClient(ENetConnection __instance, ref Error __result, int maxPeers,
        int maxChannels, int inBandwidth, int outBandwidth)
    {
        __result = __instance.CreateHostBound("127.0.0.1", 0, maxPeers, maxChannels, inBandwidth, outBandwidth);
        return false;
    }

    private static void ConnectLocal(ref string address, ref int port)
    {
        address = "127.0.0.1";
        if (port == 33771) port = _port;
    }
}
