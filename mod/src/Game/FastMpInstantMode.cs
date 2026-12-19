using System;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;

namespace SpireAdvisor.Game;

/// <summary>
/// Opt-in FastMP test bridge to the game's native FastModeType.Instant. The game reads this preference
/// from SaveManager.Instance.PrefsSave, so tests use that same value rather than altering animation code.
/// Instant is switched on only after startup (the game itself resets it during startup outside the editor),
/// and is restored before NGame.Quit saves preferences so a normal exit cannot leave Instant in the player's
/// saved settings. No timing, polling or other test waits are changed here.
/// </summary>
public static class FastMpInstantMode
{
    private static bool _guardInstalled;
    private static bool _attempted;
    private static bool _changed;
    private static bool _restored;
    private static FastModeType _previous;

    /// <summary>Install the pre-save restore hook. Only armed when the explicit FastMP Instant switch is on.</summary>
    public static void Install(Harmony harmony)
    {
        if (!LocalTestMode.Enabled || !LocalTestMode.InstantAnimations)
        {
            return;
        }
        harmony.Patch(
            AccessTools.Method(typeof(NGame), nameof(NGame.Quit)),
            prefix: new HarmonyMethod(typeof(FastMpInstantMode), nameof(BeforeGameQuit)));
        _guardInstalled = true;
    }

    /// <summary>Apply Instant after NGame.GameStartupComplete, before the test drivers begin their work.</summary>
    public static void ApplyAfterStartup()
    {
        if (!LocalTestMode.Enabled || !LocalTestMode.InstantAnimations || _attempted)
        {
            return;
        }
        _attempted = true;
        try
        {
            if (!_guardInstalled)
            {
                Log.Error("fastmp instant mode: not enabling because the pre-save restore hook was not installed");
                return;
            }

            SaveManager? saves = SaveManager.Instance;
            PrefsSave? prefs = saves?.PrefsSave;
            if (prefs == null)
            {
                Log.Error("fastmp instant mode: not enabling because game preferences are unavailable");
                return;
            }

            FastModeType previous = prefs.FastMode;
            if (previous == FastModeType.Instant)
            {
                Log.Info("fastmp instant mode: already Instant; no test override needed");
                return;
            }

            _previous = previous;
            _changed = true;
            prefs.FastMode = FastModeType.Instant;
            FastModeType actual = SaveManager.Instance.PrefsSave.FastMode;
            if (actual != FastModeType.Instant)
            {
                RestoreNow("readback mismatch after enabling");
                return;
            }
            Log.Info($"fastmp instant mode: enabled native FastMode=Instant (was {previous}); test-process only, restored before game saves preferences");
        }
        catch (Exception e)
        {
            RestoreNow("enable failed");
            Log.Error("fastmp instant mode: failed to enable native Instant: " + e);
        }
    }

    /// <summary>Restore only our override, and only while it is still active. Runs as an NGame.Quit prefix.</summary>
    private static void BeforeGameQuit()
    {
        RestoreNow("game quit");
    }

    private static void RestoreNow(string reason)
    {
        if (!_changed || _restored)
        {
            return;
        }
        try
        {
            SaveManager? saves = SaveManager.Instance;
            PrefsSave? prefs = saves?.PrefsSave;
            if (prefs == null)
            {
                Log.Warn($"fastmp instant mode: could not restore FastMode before {reason}: preferences unavailable");
                return;
            }
            if (prefs.FastMode == FastModeType.Instant)
            {
                prefs.FastMode = _previous;
                Log.Info($"fastmp instant mode: restored FastMode={_previous} before {reason}");
            }
            else
            {
                Log.Info($"fastmp instant mode: left FastMode={prefs.FastMode}; game had already changed it before {reason}");
            }
            _restored = true;
        }
        catch (Exception e)
        {
            Log.Error($"fastmp instant mode: failed to restore FastMode before {reason}: {e}");
        }
    }
}
