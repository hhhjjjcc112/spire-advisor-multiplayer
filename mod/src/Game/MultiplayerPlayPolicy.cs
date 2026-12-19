using System;

namespace SpireAdvisor.Game;

/// <summary>
/// Local-only pacing rule for automatic co-op card plays. It never changes which card is chosen; it only
/// decides when the local client may click. No cross-client state or shared clock is involved.
/// </summary>
public enum MultiplayerPlayPattern
{
    Seize = 0,
    Yield = 1,
    Cooldown = 2,
}

public enum PlayGateDecision
{
    Allow = 0,
    Wait = 1,
    Abandon = 2,
}

public enum PlayWaitReason
{
    None = 0,
    RandomYield = 1,
    OwnCooldown = 2,
}

public readonly record struct PlayGateRolls(double ChanceUnit, double DelayUnit);

public readonly record struct PlayGateResult(PlayGateDecision Decision, double AllowAtMs, PlayWaitReason Reason)
{
    public static PlayGateResult Allow => new(PlayGateDecision.Allow, 0, PlayWaitReason.None);

    public static PlayGateResult Abandon => new(PlayGateDecision.Abandon, 0, PlayWaitReason.None);
}

public static class MultiplayerPlayPolicy
{
    public static MultiplayerPlayPattern NormalizePattern(string? value)
    {
        return (value ?? "").Trim().ToLowerInvariant() switch
        {
            "yield" => MultiplayerPlayPattern.Yield,
            "cooldown" => MultiplayerPlayPattern.Cooldown,
            _ => MultiplayerPlayPattern.Seize,
        };
    }

    public static string PatternId(MultiplayerPlayPattern pattern)
    {
        return pattern switch
        {
            MultiplayerPlayPattern.Yield => "yield",
            MultiplayerPlayPattern.Cooldown => "cooldown",
            _ => "seize",
        };
    }
}

/// <summary>
/// Pure state machine for one client's local play pacing. The game bridge feeds it monotonic timestamps,
/// observed action ownership and locally generated random values. Keeping all of that outside this class
/// makes every transition deterministic and testable without Godot or the game assembly.
/// </summary>
public sealed class LocalPlayPacer
{
    public const int MinYieldDelayMs = 200;
    public const int MinYieldMaxDelayMs = 300;
    public const int MaxYieldDelayMs = 5000;
    public const int MaxOwnCooldownMs = 5000;

    public MultiplayerPlayPattern Pattern { get; private set; } = MultiplayerPlayPattern.Seize;
    public int YieldChancePercent { get; private set; } = 35;
    public int YieldMaxDelayMs { get; private set; } = 1500;
    public int OwnCooldownMs { get; private set; } = 1200;

    private bool _lastCompletedPlayerActionWasLocalCard;
    private double? _lastLocalCardIdleAtMs;
    private bool _attemptActive;
    private bool _allowed;
    private ulong _attemptKey;
    private double _allowAtMs;
    private PlayWaitReason _waitReason;

    public bool IsWaiting => _attemptActive && !_allowed && _waitReason != PlayWaitReason.None;
    public PlayWaitReason WaitingReason => IsWaiting ? _waitReason : PlayWaitReason.None;

    /// <summary>Install clamped settings. Any actual change invalidates both waiting and actor history.</summary>
    public void ApplyConfig(MultiplayerPlayPattern pattern, int yieldChancePercent, int yieldMaxDelayMs, int ownCooldownMs)
    {
        int chance = Math.Clamp(yieldChancePercent, 0, 100);
        int maxYield = Math.Clamp(yieldMaxDelayMs, MinYieldMaxDelayMs, MaxYieldDelayMs);
        int cooldown = Math.Clamp(ownCooldownMs, 0, MaxOwnCooldownMs);
        if (pattern == Pattern && chance == YieldChancePercent && maxYield == YieldMaxDelayMs && cooldown == OwnCooldownMs)
        {
            return;
        }
        Pattern = pattern;
        YieldChancePercent = chance;
        YieldMaxDelayMs = maxYield;
        OwnCooldownMs = cooldown;
        Reset();
    }

    /// <summary>Forget the pending decision and all observed actor history (e.g. leaving the combat).</summary>
    public void Reset()
    {
        _lastCompletedPlayerActionWasLocalCard = false;
        _lastLocalCardIdleAtMs = null;
        CancelAttempt();
    }

    /// <summary>Forget a pending decision when the UI pauses or the offer changes, but keep actor history.</summary>
    public void CancelAttempt()
    {
        _attemptActive = false;
        _allowed = false;
        _attemptKey = 0;
        _allowAtMs = 0;
        _waitReason = PlayWaitReason.None;
    }

    /// <summary>
    /// A new player-driven game action (ally card, potion, EndTurn, or an own card) has started/queued.
    /// It ends the old offer and invalidates any earlier cooldown grant. Internal hook actions never call this.
    /// </summary>
    public void NotePlayerActionStarted()
    {
        _lastCompletedPlayerActionWasLocalCard = false;
        _lastLocalCardIdleAtMs = null;
        CancelAttempt();
    }

    /// <summary>
    /// A player-driven action actually finished (not merely enqueued, and not a cancelled action). Only our
    /// own PlayCard arms the one-shot cooldown grant consumed by the following idle transition.
    /// </summary>
    public void NoteActionCompleted(bool localPlayCard)
    {
        _lastCompletedPlayerActionWasLocalCard = localPlayCard;
        _lastLocalCardIdleAtMs = null;
        CancelAttempt();
    }

    /// <summary>The engine is busy with a queued/running action; local cooldown cannot start yet.</summary>
    public void NoteBusy()
    {
        _lastLocalCardIdleAtMs = null;
        CancelAttempt();
    }

    /// <summary>The engine just became idle again. Start the "give teammates a chance" clock only after our card.</summary>
    public void NoteIdle(double nowMs)
    {
        _lastLocalCardIdleAtMs = _lastCompletedPlayerActionWasLocalCard ? nowMs : null;
        _lastCompletedPlayerActionWasLocalCard = false;
        CancelAttempt();
    }

    /// <summary>
    /// Called after the normal automatic-play delay whenever the local card offer is ready to click.
    /// The first call fixes the outcome for this attempt (one yield roll per opportunity); later calls only
    /// check whether its local wait has elapsed. A changed decision key starts a fresh attempt.
    /// </summary>
    public PlayGateResult Evaluate(double nowMs, ulong attemptKey, bool hasOtherActiveCandidates, PlayGateRolls rolls)
    {
        if (Pattern == MultiplayerPlayPattern.Seize || !hasOtherActiveCandidates)
        {
            CancelAttempt();
            return PlayGateResult.Allow;
        }

        if (_attemptActive && _attemptKey != attemptKey)
        {
            CancelAttempt();
        }

        if (_attemptActive)
        {
            if (_allowed)
            {
                return PlayGateResult.Allow;
            }
            if (nowMs < _allowAtMs)
            {
                return new PlayGateResult(PlayGateDecision.Wait, _allowAtMs, _waitReason);
            }
            _allowed = true;
            PlayWaitReason reason = _waitReason;
            _waitReason = PlayWaitReason.None;
            return new PlayGateResult(PlayGateDecision.Allow, _allowAtMs, reason);
        }

        _attemptActive = true;
        _attemptKey = attemptKey;
        _allowed = true;
        _allowAtMs = nowMs;
        _waitReason = PlayWaitReason.None;

        if (Pattern == MultiplayerPlayPattern.Yield)
        {
            double chance = Math.Clamp(rolls.ChanceUnit, 0.0, 0.999999999);
            if (YieldChancePercent <= 0 || chance * 100.0 >= YieldChancePercent)
            {
                return PlayGateResult.Allow;
            }
            double delayUnit = Math.Clamp(rolls.DelayUnit, 0.0, 1.0);
            int extraMs = MinYieldDelayMs
                + (int)Math.Round((YieldMaxDelayMs - MinYieldDelayMs) * delayUnit, MidpointRounding.AwayFromZero);
            _allowAtMs = nowMs + extraMs;
            _waitReason = PlayWaitReason.RandomYield;
            _allowed = false;
            return new PlayGateResult(PlayGateDecision.Wait, _allowAtMs, _waitReason);
        }

        // Cooldown: only for the one idle moment immediately following our own last card. Any later busy
        // transition or observed non-local-card action has already cleared this anchor.
        if (OwnCooldownMs <= 0 || _lastLocalCardIdleAtMs is not double idleAtMs)
        {
            return PlayGateResult.Allow;
        }
        double cooldownEndsAtMs = idleAtMs + OwnCooldownMs;
        if (nowMs >= cooldownEndsAtMs)
        {
            return PlayGateResult.Allow;
        }
        _allowAtMs = cooldownEndsAtMs;
        _waitReason = PlayWaitReason.OwnCooldown;
        _allowed = false;
        return new PlayGateResult(PlayGateDecision.Wait, _allowAtMs, _waitReason);
    }
}
