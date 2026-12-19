using System;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Ftue;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisor.Game;

/// <summary>
/// FastMP headless local-test helper. Headless clients cannot receive OS mouse/keyboard input, so once the
/// co-op character-select lobby appears this driver selects the target character and presses ConfirmButton
/// (ready) through the same Godot nodes that GUI clicks would use. Only active when FastMP test mode is enabled
/// AND the process runs with Godot's headless display server (or a "--headless" command-line flag); the GUI
/// host and normal launches are never affected.
/// </summary>
public static class FastMpHeadlessLobby
{
    public static bool IsHeadless { get; private set; }

    private static bool _armedValid;
    private static ulong _armedId;
    private static bool _confirmed;
    private static double _lastActionMs = -10000;
    private static int _loggedPhase = -1;
    private static string _target = "IRONCLAD";
    private static bool _forceLobbyAuto;
    private static double _holdAutoMs;
    private static double _screenSeenMs;

    public static void Init()
    {
        IsHeadless = string.Equals(DisplayServer.GetName(), "headless", StringComparison.OrdinalIgnoreCase);
        if (!IsHeadless)
        {
            foreach (string arg in System.Environment.GetCommandLineArgs())
            {
                if (arg.TrimStart('-').Equals("headless", StringComparison.OrdinalIgnoreCase))
                {
                    IsHeadless = true;
                    break;
                }
            }
        }
        string env = (System.Environment.GetEnvironmentVariable("SPIRE_ADVISOR_FASTMP_CHARACTER") ?? "").Trim();
        if (env.Length > 0)
        {
            _target = env.ToUpperInvariant();
        }
        string force = (System.Environment.GetEnvironmentVariable("SPIRE_ADVISOR_FASTMP_LOBBY_AUTO") ?? "").Trim();
        _forceLobbyAuto = force.Equals("1", StringComparison.OrdinalIgnoreCase)
            || force.Equals("true", StringComparison.OrdinalIgnoreCase)
            || force.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || force.Equals("on", StringComparison.OrdinalIgnoreCase);
        // Optional test-only hold for an auto-driven GUI host: let headless clients connect and ready up
        // before the host presses Confirm, so the host does not start the run with only the first joiner.
        int holdMs = 0;
        string hold = (System.Environment.GetEnvironmentVariable("SPIRE_ADVISOR_FASTMP_LOBBY_HOLD_MS") ?? "").Trim();
        if (int.TryParse(hold, out int parsedHold))
        {
            holdMs = Math.Clamp(parsedHold, 0, 120000);
        }
        _holdAutoMs = holdMs;
        _screenSeenMs = 0;
        if (LocalTestMode.Enabled && (IsHeadless || _forceLobbyAuto))
        {
            Log.Info($"fastmp lobby driver armed (slot={LocalTestMode.SlotLabel}, target={_target}, headless={IsHeadless}, forceAuto={_forceLobbyAuto}, holdMs={holdMs}, shared={LocalTestMode.SharedServer})");
        }
    }

    private static void Phase(int phase, string msg)
    {
        if (_loggedPhase == phase)
        {
            return;
        }
        _loggedPhase = phase;
        Log.Info("fastmp headless lobby: " + msg);
    }

    public static void Tick(double nowMs)
    {
        if (!LocalTestMode.Enabled || !(IsHeadless || _forceLobbyAuto))
        {
            return;
        }
        try
        {
            RunManager? rm = RunManager.Instance;
            if (rm != null && rm.IsInProgress)
            {
                if (!_armedValid && _loggedPhase != 10)
                {
                    Phase(10, "run started; lobby driver idle");
                }
                _armedValid = false;
                _confirmed = false;
                return;
            }
            if (nowMs - _lastActionMs < 250)
            {
                return;
            }
            NGame? game = NGame.Instance;
            if (game == null || !GodotObject.IsInstanceValid(game))
            {
                return;
            }
            // Dismiss a first-run/tutorial modal that pops over the lobby (e.g. accept tutorials / ascension).
            if (NModalContainer.Instance?.OpenModal is NFtue ftue && GodotObject.IsInstanceValid(ftue))
            {
                _lastActionMs = nowMs;
                Phase(20, $"dismissing modal {ftue.GetType().Name}");
                Assist.TryDismissFtueModal();
                return;
            }
            NCharacterSelectScreen? screen = null;
            foreach (NCharacterSelectScreen candidate in Assist.FindAll<NCharacterSelectScreen>(game))
            {
                if (GodotObject.IsInstanceValid(candidate) && candidate.IsInsideTree() && candidate.IsVisibleInTree())
                {
                    screen = candidate;
                    break;
                }
            }
            if (screen == null || screen.Lobby == null)
            {
                Phase(0, "waiting for co-op character-select screen");
                return;
            }
            ulong id = screen.GetInstanceId();
            if (!_armedValid || _armedId != id)
            {
                _armedValid = true;
                _armedId = id;
                _confirmed = false;
                _screenSeenMs = nowMs;
                Phase(1, $"screen ready (id={id})");
            }
            if (_confirmed)
            {
                return; // already pressed ready; host starts the run once everyone is ready
            }
            if (_holdAutoMs > 0 && nowMs - _screenSeenMs < _holdAutoMs)
            {
                Phase(6, $"holding auto-ready for {_holdAutoMs - (nowMs - _screenSeenMs):0}ms so clients can join");
                return;
            }
            Node? container = screen.GetNodeOrNull("CharSelectButtons/ButtonContainer");
            if (container == null || !GodotObject.IsInstanceValid(container))
            {
                return;
            }
            NCharacterSelectButton? targetBtn = null;
            foreach (NCharacterSelectButton btn in Assist.FindAll<NCharacterSelectButton>(container))
            {
                if (!GodotObject.IsInstanceValid(btn) || btn.Character == null || btn.IsLocked || !btn.Visible)
                {
                    continue;
                }
                if (string.Equals(_target, "RANDOM", StringComparison.OrdinalIgnoreCase))
                {
                    if (btn.IsRandom && btn.Character is RandomCharacter)
                    {
                        targetBtn = btn;
                        break;
                    }
                }
                else if (!btn.IsRandom && string.Equals(btn.Character.Id.Entry, _target, StringComparison.OrdinalIgnoreCase))
                {
                    targetBtn = btn;
                    break;
                }
            }
            if (targetBtn == null)
            {
                Phase(2, $"target character {_target} not available");
                return;
            }
            if (!targetBtn.IsSelected)
            {
                _lastActionMs = nowMs;
                targetBtn.Select();
                Phase(3, $"selected {_target}");
                return;
            }
            NButton? confirm = screen.GetNodeOrNull<NButton>("ConfirmButton");
            if (confirm == null || !GodotObject.IsInstanceValid(confirm) || !confirm.Visible || !confirm.IsEnabled)
            {
                Phase(4, "waiting for ConfirmButton to become clickable");
                return;
            }
            _confirmed = true;
            _lastActionMs = nowMs;
            confirm.ForceClick();
            Phase(5, "clicked ConfirmButton (ready) for " + _target);
        }
        catch (Exception e)
        {
            Log.Warn("fastmp headless lobby driver error: " + e.Message);
        }
    }
}
