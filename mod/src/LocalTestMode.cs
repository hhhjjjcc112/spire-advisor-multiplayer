using System;
using System.Collections.Generic;

namespace SpireAdvisor;

/// <summary>
/// Opt-in local multi-instance test mode driven only by the game command line ("-fastmp" / "-clientId N").
/// Normal launches keep the default single-service, attach-first behaviour. In FastMP each instance owns a fixed
/// loopback port, skips external-server probing, uses isolated log files and limits CPU threads for its sidecar.
/// Recognised slots: host = 47800, clientId 1000 = 47801, 1001 = 47802, 1002 = 47803.
/// </summary>
public static class LocalTestMode
{
    public const int HostPort = 47800;
    public const int TestCpuThreads = 2;

    public static bool Enabled { get; private set; }
    /// <summary>When true (env SPIRE_ADVISOR_FASTMP_SHARED_SERVER=1), all FastMP instances share the host's single
    /// loopback server on <see cref="SharedServerPort"/> instead of owning a per-slot port.</summary>
    public static bool SharedServer { get; private set; }
    /// <summary>Loopback port of the shared FastMP inference backend (env SPIRE_ADVISOR_FASTMP_SERVER_PORT; default 47800).</summary>
    public static int SharedServerPort { get; private set; } = HostPort;
    /// <summary>Opt-in use of the game's native Instant presentation mode in this FastMP process
    /// (env SPIRE_ADVISOR_FASTMP_INSTANT=1). It is applied and restored at runtime, never saved by the mod.</summary>
    public static bool InstantAnimations { get; private set; }
    public static bool HasClientId { get; private set; }
    public static int ClientId { get; private set; }
    public static string Slot { get; private set; } = "host";
    public static int Port { get; private set; } = HostPort;
    public static int Pid { get; private set; } = Environment.ProcessId;

    /// <summary>Empty in normal mode; "-fastmp-{slot}-{pid}" in local test mode.</summary>
    public static string LogSuffix => Enabled ? $"-fastmp-{Slot}-{Pid}" : "";

    public static string SlotLabel => HasClientId && ClientId > 0 ? $"{Slot} (clientId={ClientId})" : "host";
    public static bool IsHost => !HasClientId;

    public static void ConfigureFromArgs(string[]? args = null)
    {
        Enabled = false;
        SharedServer = false;
        SharedServerPort = HostPort;
        InstantAnimations = false;
        HasClientId = false;
        ClientId = 0;
        Slot = "host";
        Port = HostPort;
        Pid = Environment.ProcessId;

        string[] argv = args ?? Environment.GetCommandLineArgs();
        bool fastMp = false;
        bool sawClientId = false;
        int clientId = 0;
        for (int i = 0; i < argv.Length; i++)
        {
            string raw = (argv[i] ?? "").Trim().Trim('"');
            if (raw.Length == 0)
            {
                continue;
            }
            string token = raw.TrimStart('-');
            if (token.Equals("fastmp", StringComparison.OrdinalIgnoreCase))
            {
                fastMp = true;
                continue;
            }
            if (token.StartsWith("clientId", StringComparison.OrdinalIgnoreCase))
            {
                sawClientId = true;
                int eq = raw.IndexOf('=');
                string val = eq >= 0 ? raw.Substring(eq + 1) : "";
                if (val.Length == 0 && i + 1 < argv.Length)
                {
                    string next = (argv[i + 1] ?? "").Trim().Trim('"');
                    if (int.TryParse(next, out _))
                    {
                        val = next;
                        i++;
                    }
                }
                if (int.TryParse(val, out int parsed))
                {
                    clientId = parsed;
                }
                continue;
            }
        }

        Enabled = fastMp || sawClientId;
        if (!Enabled)
        {
            return;
        }
        string instant = (Environment.GetEnvironmentVariable("SPIRE_ADVISOR_FASTMP_INSTANT") ?? "").Trim();
        InstantAnimations = instant.Equals("1", StringComparison.OrdinalIgnoreCase)
            || instant.Equals("true", StringComparison.OrdinalIgnoreCase)
            || instant.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || instant.Equals("on", StringComparison.OrdinalIgnoreCase);
        string shared = (Environment.GetEnvironmentVariable("SPIRE_ADVISOR_FASTMP_SHARED_SERVER") ?? "").Trim();
        SharedServer = shared.Equals("1", StringComparison.OrdinalIgnoreCase)
            || shared.Equals("true", StringComparison.OrdinalIgnoreCase)
            || shared.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || shared.Equals("on", StringComparison.OrdinalIgnoreCase);
        string serverPortRaw = (Environment.GetEnvironmentVariable("SPIRE_ADVISOR_FASTMP_SERVER_PORT") ?? "").Trim();
        if (int.TryParse(serverPortRaw, out int sharedServerPort) && sharedServerPort >= 1024 && sharedServerPort <= 65535)
        {
            SharedServerPort = sharedServerPort;
        }
        HasClientId = sawClientId && clientId > 0;
        ClientId = HasClientId ? clientId : 0;
        if (!HasClientId)
        {
            Slot = "host";
            Port = SharedServer ? SharedServerPort : HostPort;
            return;
        }
        Slot = $"join{clientId}";
        // Fixed, deterministic mapping. 1000/1001/1002 -> 47801/47802/47803; nearby ids extend linearly.
        int mapped = clientId switch
        {
            1000 => 47801,
            1001 => 47802,
            1002 => 47803,
            >= 1000 and <= 1198 => HostPort + (clientId - 999),
            _ => HostPort,
        };
        Port = mapped;
        if (clientId < 1000 || clientId > 1198)
        {
            Slot = "host";
        }
        if (SharedServer)
        {
            // Shared local-test backend: every instance targets the host's single server on HostPort.
            Port = SharedServerPort;
        }
    }

    public static IEnumerable<KeyValuePair<string, string>> CpuLimitEnvironment()
    {
        if (!Enabled)
        {
            yield break;
        }
        string threads = TestCpuThreads.ToString();
        yield return new KeyValuePair<string, string>("OMP_NUM_THREADS", threads);
        yield return new KeyValuePair<string, string>("MKL_NUM_THREADS", threads);
        yield return new KeyValuePair<string, string>("OPENBLAS_NUM_THREADS", threads);
        yield return new KeyValuePair<string, string>("NUMEXPR_NUM_THREADS", threads);
    }

}
