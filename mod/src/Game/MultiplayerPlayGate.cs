using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisor.Game;

/// <summary>
/// Reads the game's already-replicated public combat state at the local AutoPlay click point and feeds the
/// pure <see cref="LocalPlayPacer"/>. All state in this class is local: no peer is asked to agree on a clock,
/// permutation, token or counter. If ownership or idle state is uncertain, Allow/Abandon beats waiting blindly.
/// </summary>
public sealed class MultiplayerPlayGate
{
    private readonly LocalPlayPacer _pacer = new LocalPlayPacer();
    private readonly HashSet<uint> _seenActionIds = new HashSet<uint>();
    private static readonly EventInfo? s_justBeforeFinished = typeof(GameAction).GetEvent(
        "JustBeforeFinished", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    private static readonly EventInfo? s_beforeCancelled = typeof(GameAction).GetEvent(
        "BeforeCancelled", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    private RunManager? _boundRm;
    private RunState? _boundRun;
    private ActionQueueSet? _boundSet;
    private object? _boundCombat;
    private Player? _local;
    private bool _wasBusy;
    private PlayGateResult _lastResult = PlayGateResult.Allow;
    private ulong _reportedWaitKey;

    /// <summary>Changes whenever a new action or a local cancellation makes any pending AutoPlay schedule stale.</summary>
    public ulong OpportunityVersion { get; private set; }

    public bool IsWaiting => _lastResult.Decision == PlayGateDecision.Wait;
    public PlayWaitReason WaitingReason => IsWaiting ? _lastResult.Reason : PlayWaitReason.None;
    public MultiplayerPlayPattern Pattern => _pacer.Pattern;
    public bool PacesLocalPlays => _pacer.Pattern != MultiplayerPlayPattern.Seize;

    public void ApplyConfig(Config cfg)
    {
        MultiplayerPlayPattern pattern = MultiplayerPlayPolicy.NormalizePattern(cfg.MultiplayerPlayPattern);
        _pacer.ApplyConfig(
            pattern,
            cfg.MultiplayerYieldChancePercent,
            cfg.MultiplayerYieldMaxDelayMs,
            cfg.MultiplayerOwnCooldownMs);
        _lastResult = PlayGateResult.Allow;
        _reportedWaitKey = 0;
        OpportunityVersion++;
    }

    /// <summary>Forget the run, pending decision and observed actor history.</summary>
    public void Reset()
    {
        ClearTracking();
        _lastResult = PlayGateResult.Allow;
        _reportedWaitKey = 0;
        OpportunityVersion++;
    }

    /// <summary>Pause, UI rebuild or a changed setting invalidates a wait but preserves the run binding.</summary>
    public void CancelPending()
    {
        if (_lastResult.Decision == PlayGateDecision.Wait || _pacer.IsWaiting)
        {
            OpportunityVersion++;
        }
        _pacer.CancelAttempt();
        _lastResult = PlayGateResult.Allow;
        _reportedWaitKey = 0;
    }

    /// <summary>
    /// Poll once per AutoPlay tick. Only public, replicated combat state and action ownership are inspected.
    /// </summary>
    public void Observe(double nowMs, RunState? run, bool paused)
    {
        RunManager? rm = RunManager.Instance;
        ActionQueueSet? set = rm?.ActionQueueSet;
        CombatManager? cm = CombatManager.Instance;
        if (run == null || rm == null || set == null || run.Players.Count <= 1)
        {
            if (_boundRun != null || _boundSet != null)
            {
                ClearTracking();
                OpportunityVersion++;
            }
            CancelPending();
            return;
        }

        if (!ReferenceEquals(run, _boundRun) || !ReferenceEquals(rm, _boundRm) || !ReferenceEquals(set, _boundSet))
        {
            ClearTracking();
            _boundRm = rm;
            _boundRun = run;
            _boundSet = set;
            OpportunityVersion++;
        }

        object? combat = cm?._turnState?.State;
        if (!ReferenceEquals(combat, _boundCombat))
        {
            _boundCombat = combat;
            _seenActionIds.Clear();
            _pacer.Reset();
            _wasBusy = false;
            _lastResult = PlayGateResult.Allow;
            _reportedWaitKey = 0;
            OpportunityVersion++;
        }

        if (combat == null || cm == null)
        {
            CancelPending();
            return;
        }

        _local = LocalSeat.Me(run);
        if (_local == null)
        {
            CancelPending();
            return;
        }

        if (TrackNewActions(rm, set))
        {
            OpportunityVersion++;
            _lastResult = PlayGateResult.Allow;
        }

        // Only the local seat's queue plus the shared executor determine whether this client can click.
        // Another seat's queued/paused action alone does not make the local hand unplayable (see Scanner.Quiet).
        bool localBusy = IsLocalEngineBusy(rm, set, _local.NetId);
        if (localBusy)
        {
            if (!_wasBusy)
            {
                _wasBusy = true;
                OpportunityVersion++;
            }
            _pacer.NoteBusy();
            _lastResult = PlayGateResult.Allow;
            _reportedWaitKey = 0;
        }
        else if (_wasBusy)
        {
            _wasBusy = false;
            _pacer.NoteIdle(nowMs);
            _lastResult = PlayGateResult.Allow;
            _reportedWaitKey = 0;
        }

        if (paused && (_lastResult.Decision != PlayGateDecision.Allow || _pacer.IsWaiting))
        {
            CancelPending();
        }
    }

    /// <summary>
    /// Evaluate only at the point where AutoPlay would otherwise click a combat PlayCard. Seize is passed
    /// straight through so the existing path and timing remain untouched.
    /// </summary>
    public PlayGateResult Evaluate(double nowMs, ulong decisionKey, RunState? run)
    {
        if (_pacer.Pattern == MultiplayerPlayPattern.Seize)
        {
            return PlayGateResult.Allow;
        }
        if (_boundRun == null || _boundRm == null || _boundSet == null || _boundCombat == null
            || run == null || !ReferenceEquals(run, _boundRun))
        {
            _pacer.CancelAttempt();
            _lastResult = PlayGateResult.Allow;
            return PlayGateResult.Abandon;
        }
        if (IsLocalEngineBusy(_boundRm, _boundSet, _local?.NetId ?? 0UL))
        {
            // Our own queued/running action (or the executor) won the race. Let the next local idle scan schedule afresh.
            _pacer.CancelAttempt();
            _lastResult = PlayGateResult.Allow;
            _reportedWaitKey = 0;
            return PlayGateResult.Abandon;
        }

        bool otherCandidates = HasOtherActiveCandidates(_boundRun);
        PlayGateRolls rolls = _pacer.Pattern == MultiplayerPlayPattern.Yield ? NextRolls() : default;
        PlayGateResult result = _pacer.Evaluate(nowMs, decisionKey, otherCandidates, rolls);

        if (result.Decision == PlayGateDecision.Wait)
        {
            if (_reportedWaitKey != decisionKey || _lastResult.Decision != PlayGateDecision.Wait || _lastResult.Reason != result.Reason)
            {
                _reportedWaitKey = decisionKey;
                int extraMs = Math.Max(0, (int)Math.Ceiling(result.AllowAtMs - nowMs));
                Log.Info(result.Reason == PlayWaitReason.RandomYield
                    ? $"autoplay co-op: random yield, deferring {extraMs}ms"
                    : $"autoplay co-op: cooldown after own card, giving allies {extraMs}ms");
            }
        }
        else if (result.Decision == PlayGateDecision.Allow && _lastResult.Decision == PlayGateDecision.Wait)
        {
            Log.Info(_lastResult.Reason == PlayWaitReason.RandomYield
                ? "autoplay co-op: yield wait elapsed, proceeding"
                : "autoplay co-op: cooldown elapsed, proceeding");
            _reportedWaitKey = 0;
        }
        _lastResult = result;
        return result;
    }

    public string PatternLabel(bool zh)
    {
        return _pacer.Pattern switch
        {
            MultiplayerPlayPattern.Yield => zh ? "随机退让" : "Random yield",
            MultiplayerPlayPattern.Cooldown => zh ? "连出让牌" : "Cooldown yield",
            _ => zh ? "随机抢占" : "Random seize",
        };
    }

    public string WaitLabel(bool zh)
    {
        return WaitingReason switch
        {
            PlayWaitReason.RandomYield => zh ? "退让中" : "yielding",
            PlayWaitReason.OwnCooldown => zh ? "让队友先出" : "allies first",
            _ => "",
        };
    }

    private void ClearTracking()
    {
        _boundRm = null;
        _boundRun = null;
        _boundSet = null;
        _boundCombat = null;
        _local = null;
        _seenActionIds.Clear();
        _wasBusy = false;
        _pacer.Reset();
    }

    private sealed class CompletionWatch
    {
        public bool Cancelled;
    }

    /// <summary>
    /// Hook this action instance's cancellation and finish events. A GameAction that called Cancel() inside
    /// ExecuteAction still reaches JustBeforeFinished with State overwritten to Finished, so the cancellation
    /// flag is required to avoid treating an invalid/cancelled PlayCard as an actual successful play.
    /// Reflection avoids the publicized field/event name ambiguity while working on the runtime assembly.
    /// </summary>
    private void HookActionCompletion(GameAction action)
    {
        if (s_justBeforeFinished == null || s_beforeCancelled == null)
        {
            return;
        }
        CompletionWatch watch = new CompletionWatch();
        try
        {
            s_beforeCancelled.AddEventHandler(action, new Action<GameAction>(_ => watch.Cancelled = true));
            s_justBeforeFinished.AddEventHandler(action, new Action<GameAction>(a => OnTrackedActionFinished(a, watch)));
        }
        catch
        {
            // Fail safe: without reliable cancellation + completion signals cooldown simply never arms.
        }
    }

    /// <summary>
    /// Invoked by the game only for actions that genuinely reached Finished. Cancelled PlayCards never call
    /// this. Internal hook actions were never hooked, so they cannot erase or arm a cooldown grant.
    /// </summary>
    private void OnTrackedActionFinished(GameAction action, CompletionWatch watch)
    {
        if (watch.Cancelled || !ActionQueueSet.IsGameActionPlayerDriven(action))
        {
            return;
        }
        bool localPlayCard = false;
        if (action is PlayCardAction card && _local != null)
        {
            ulong localId = _local.NetId;
            localPlayCard = ReferenceEquals(card.Player, _local) || (localId != 0UL && card.OwnerId == localId);
        }
        _pacer.NoteActionCompleted(localPlayCard);
        _lastResult = PlayGateResult.Allow;
        _reportedWaitKey = 0;
    }

    private bool TrackNewActions(RunManager rm, ActionQueueSet set)
    {
        List<GameAction>? fresh = null;
        List<ActionQueueSet.ActionQueue> queues = set._actionQueues;
        for (int i = 0; i < queues.Count; i++)
        {
            List<GameAction>? actions = queues[i]?.actions;
            if (actions == null)
            {
                continue;
            }
            for (int j = 0; j < actions.Count; j++)
            {
                GameAction action = actions[j];
                if (action?.Id is uint id && !_seenActionIds.Contains(id))
                {
                    (fresh ??= new List<GameAction>()).Add(action);
                }
            }
        }
        GameAction? running = rm.ActionExecutor.CurrentlyRunningAction;
        if (running?.Id is uint runningId && !_seenActionIds.Contains(runningId))
        {
            (fresh ??= new List<GameAction>()).Add(running);
        }
        if (fresh == null)
        {
            return false;
        }

        fresh.Sort((a, b) => (a.Id ?? 0).CompareTo(b.Id ?? 0));
        bool changed = false;
        for (int i = 0; i < fresh.Count; i++)
        {
            GameAction action = fresh[i];
            if (action.Id is not uint id || !_seenActionIds.Add(id))
            {
                continue;
            }
            if (ActionQueueSet.IsGameActionPlayerDriven(action)
                && action.State is GameActionState.WaitingForExecution or GameActionState.Executing
                    or GameActionState.GatheringPlayerChoice or GameActionState.ReadyToResumeExecuting)
            {
                // Only player-driven actions end an opportunity. Hook/system actions still run through the
                // executor but must not erase a cooldown grant while our card is resolving.
                _pacer.NotePlayerActionStarted();
                HookActionCompletion(action);
                changed = true;
            }
        }
        return changed;
    }

    private static bool IsLocalEngineBusy(RunManager rm, ActionQueueSet set, ulong localNetId)
    {
        ActionExecutor executor = rm.ActionExecutor;
        if (executor.IsRunning || executor.CurrentlyRunningAction != null)
        {
            return true;
        }
        List<ActionQueueSet.ActionQueue> queues = set._actionQueues;
        for (int i = 0; i < queues.Count; i++)
        {
            ActionQueueSet.ActionQueue? queue = queues[i];
            if (queue != null && queue.ownerId == localNetId)
            {
                return queue.actions.Count > 0;
            }
        }
        return false;
    }

    private bool HasOtherActiveCandidates(RunState run)
    {
        CombatManager? cm = CombatManager.Instance;
        if (cm == null || _local == null)
        {
            return false;
        }
        for (int i = 0; i < run.Players.Count; i++)
        {
            Player p = run.Players[i];
            if (ReferenceEquals(p, _local) || p.NetId == _local.NetId)
            {
                continue;
            }
            if (p.PlayerCombatState == null || p.Creature == null || !p.Creature.IsAlive)
            {
                continue;
            }
            if (cm.IsPlayerReadyToEndTurn(p))
            {
                continue;
            }
            return true;
        }
        return false;
    }

    private static PlayGateRolls NextRolls()
    {
        // OS-backed local randomness for pacing only. Never touches the game's seed or RNG streams.
        double chance = RandomNumberGenerator.GetInt32(0, 1_000_000) / 1_000_000.0;
        double delay = RandomNumberGenerator.GetInt32(0, 1_000_000) / 1_000_000.0;
        return new PlayGateRolls(chance, delay);
    }
}
