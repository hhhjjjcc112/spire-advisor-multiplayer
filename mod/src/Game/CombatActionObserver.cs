using System;
using System.Collections.Generic;
using System.Reflection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisor.Game;

/// <summary>
/// Read-only attribution of combat changes to a teammate's card play. It follows the game's already-replicated
/// action queues and completion events, independently of Auto-Play. This is not a network observer: nothing is
/// sent to peers and unknown ownership/completion always fails open.
///
/// A card can touch the public state several times while resolving. All those frames belong to one window.
/// Seeing a foreign player-driven action, a cancellation or a new combat/world immediately makes that window
/// ambiguous, so the advisor recomputes rather than guessing.
/// </summary>
public sealed class CombatActionObserver
{
    private static readonly EventInfo? s_justBeforeFinished = typeof(GameAction).GetEvent(
        "JustBeforeFinished", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    private static readonly EventInfo? s_beforeCancelled = typeof(GameAction).GetEvent(
        "BeforeCancelled", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private sealed class Tracked
    {
        public bool TeammateCard;
        public bool Cancelled;
        public bool Finished;
    }

    private readonly HashSet<uint> _seen = new HashSet<uint>();
    private readonly Dictionary<uint, Tracked> _tracked = new Dictionary<uint, Tracked>();
    private readonly HashSet<uint> _activeTeammateCards = new HashSet<uint>();
    private int _world;
    private RunState? _run;
    private CombatManager? _combatManager;
    private object? _combat;
    private Player? _local;
    private bool _windowTeammateCompleted;
    private bool _windowAmbiguous;
    private bool _windowInvalidated;
    private string _ambiguousWhy = "";

    // Diagnostics only; cleared with each consumed window.
    public bool LastWindowCandidate { get; private set; }
    public bool LastWindowAmbiguous { get; private set; }
    public string LastWindowWhy { get; private set; } = "";

    private void MarkAmbiguous(string why)
    {
        _windowAmbiguous = true;
        if (_ambiguousWhy.Length == 0)
        {
            _ambiguousWhy = why;
        }
    }

    /// <summary>Call once per rendered frame, before Advisor's throttled scan.</summary>
    public void Tick()
    {
        try
        {
            RunManager? rm = RunManager.Instance;
            CombatManager? cm = CombatManager.Instance;
            RunState? run = rm?.DebugOnlyGetState();
            object? combat = cm?._turnState?.State;
            if (rm == null || cm == null || run == null || run.Players.Count <= 1 || combat == null)
            {
                ForgetWorld();
                return;
            }
            if (!ReferenceEquals(run, _run) || !ReferenceEquals(cm, _combatManager) || !ReferenceEquals(combat, _combat))
            {
                ForgetWorld();
                _run = run;
                _combatManager = cm;
                _combat = combat;
                _world++;
            }
            _local = LocalSeat.Me(run);
            if (_local == null || _local.NetId == 0UL)
            {
                return;
            }
            TrackNewActions(rm, rm.ActionQueueSet);
        }
        catch
        {
            // Attribution is an optimization. Any observation failure must simply make the change unknown.
            MarkAmbiguous("observer-exception");
        }
    }

    /// <summary>
    /// Consume the attribution window for the next scan. Only a positive teammate-card window with no mixed
    /// activity returns true; all other cases return false and therefore retain the normal recompute path.
    /// </summary>
    public bool TakeTeammateCardWindow()
    {
        bool ambiguous = _windowAmbiguous || _windowInvalidated;
        bool candidate = _activeTeammateCards.Count > 0 || _windowTeammateCompleted;
        LastWindowCandidate = candidate;
        LastWindowAmbiguous = ambiguous;
        LastWindowWhy = ambiguous ? ("amb=" + _ambiguousWhy + ";inv=" + _windowInvalidated
            + ";active=" + _activeTeammateCards.Count + ";completed=" + _windowTeammateCompleted) : "";
        _windowAmbiguous = false;
        _windowInvalidated = false;
        _windowTeammateCompleted = false;
        _ambiguousWhy = "";
        return candidate && !ambiguous;
    }

    private void ForgetWorld()
    {
        if (_run != null || _combat != null || _seen.Count > 0)
        {
            _world++;
        }
        _run = null;
        _combatManager = null;
        _combat = null;
        _local = null;
        _seen.Clear();
        _tracked.Clear();
        _activeTeammateCards.Clear();
        _windowTeammateCompleted = false;
        _windowAmbiguous = false;
        _windowInvalidated = false;
        _ambiguousWhy = "";
    }

    private bool IsTeammateCardAction(GameAction action)
    {
        if (action is not PlayCardAction card || _local == null)
        {
            return false;
        }
        try
        {
            if (card.Player != null && card.Player.NetId != 0UL)
            {
                return card.Player.NetId != _local.NetId;
            }
            ulong owner = card.OwnerId;
            return owner != 0UL && owner != _local.NetId;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsExecutingState(GameAction action) =>
        action.State is GameActionState.Executing
            or GameActionState.GatheringPlayerChoice
            or GameActionState.ReadyToResumeExecuting;

    private void TrackNewActions(RunManager rm, ActionQueueSet set)
    {
        List<ActionQueueSet.ActionQueue> queues = set._actionQueues;
        HashSet<uint> present = new HashSet<uint>();
        for (int i = 0; i < queues.Count; i++)
        {
            List<GameAction>? actions = queues[i]?.actions;
            if (actions == null)
            {
                continue;
            }
            for (int j = 0; j < actions.Count; j++)
            {
                if (actions[j]?.Id is uint queuedId) present.Add(queuedId);
                ObserveAction(actions[j]);
            }
        }
        if (rm.ActionExecutor.CurrentlyRunningAction?.Id is uint runningId) present.Add(runningId);
        ObserveAction(rm.ActionExecutor.CurrentlyRunningAction);

        // A card whose state changes between discovery ticks may already be running without a new ID.
        for (int i = 0; i < queues.Count; i++)
        {
            List<GameAction>? actions = queues[i]?.actions;
            if (actions == null)
            {
                continue;
            }
            for (int j = 0; j < actions.Count; j++)
            {
                RefreshRunningState(actions[j]);
            }
        }
        RefreshRunningState(rm.ActionExecutor.CurrentlyRunningAction);

        // If an id disappears without either completion or cancellation, never let the provisional credit
        // survive into a later, unrelated state change.
        if (_activeTeammateCards.Count > 0)
        {
            List<uint>? gone = null;
            foreach (uint id in _activeTeammateCards)
            {
                if (!present.Contains(id))
                {
                    (gone ??= new List<uint>()).Add(id);
                }
            }
            if (gone != null)
            {
                for (int i = 0; i < gone.Count; i++)
                {
                    _activeTeammateCards.Remove(gone[i]);
                }
                MarkAmbiguous("gone=" + string.Join(",", gone));
                _windowInvalidated = true;
            }
        }
    }

    private void ObserveAction(GameAction? action)
    {
        if (action?.Id is not uint id || !_seen.Add(id) || !ActionQueueSet.IsGameActionPlayerDriven(action))
        {
            return;
        }
        Tracked tracked = new Tracked { TeammateCard = IsTeammateCardAction(action) };
        _tracked[id] = tracked;
        if (!HookCompletion(action, id, tracked))
        {
            MarkAmbiguous("hook-failed");
            return;
        }
        RefreshRunningState(action);
    }

    private void RefreshRunningState(GameAction? action)
    {
        if (action?.Id is not uint id || !_tracked.TryGetValue(id, out Tracked? tracked) || tracked.Finished
            || !IsExecutingState(action))
        {
            return;
        }
        if (tracked.TeammateCard)
        {
            _activeTeammateCards.Add(id);
        }
        else
        {
            MarkAmbiguous("executing=" + action.GetType().Name);
        }
    }

    private bool HookCompletion(GameAction action, uint id, Tracked tracked)
    {
        if (s_justBeforeFinished == null || s_beforeCancelled == null)
        {
            MarkAmbiguous("no-hook-events");
            return false;
        }
        int world = _world;
        try
        {
            s_beforeCancelled.AddEventHandler(action, new Action<GameAction>(_ =>
            {
                if (world == _world)
                {
                    tracked.Cancelled = true;
                    // Cancellation is itself an observation failure for the provisional window. Remove any
                    // execution credit immediately: some actions only raise BeforeCancelled and never reach
                    // JustBeforeFinished, which must not leave this id active for unrelated future changes.
                    _activeTeammateCards.Remove(id);
                    MarkAmbiguous("cancel=" + action.GetType().Name);
                    _windowInvalidated = true;
                }
            }));
            s_justBeforeFinished.AddEventHandler(action, new Action<GameAction>(_ =>
            {
                if (world != _world || tracked.Finished)
                {
                    return;
                }
                tracked.Finished = true;
                _activeTeammateCards.Remove(id);
                if (tracked.TeammateCard && !tracked.Cancelled)
                {
                    _windowTeammateCompleted = true;
                }
                else
                {
                    // Cancelled teammate cards, local cards and any other completed player action are not
                    // evidence that the observed change was caused only by a successful teammate card.
                    MarkAmbiguous("finish=" + action.GetType().Name + ";teammate=" + tracked.TeammateCard + ";cancelled=" + tracked.Cancelled);
                    if (tracked.Cancelled && tracked.TeammateCard)
                    {
                        _windowInvalidated = true;
                    }
                }
            }));
            return true;
        }
        catch
        {
            MarkAmbiguous("hook-exception");
            return false;
        }
    }
}
