using System;

namespace SpireAdvisor.Advisor;

/// <summary>Whether the advice currently associated with a decision can still be presented as current.</summary>
public enum AdviceFreshness
{
    /// <summary>No advice has been requested for the current decision.</summary>
    None,
    /// <summary>A request for the current advice generation is in flight.</summary>
    Pending,
    /// <summary>The reply belongs to the latest observed, relevant state.</summary>
    Fresh,
    /// <summary>A teammate's card changed only public context; the retained advice predates that change.</summary>
    Stale,
}

/// <summary>
/// The result of comparing two observations. Only a positive teammate-card attribution can suppress a request;
/// everything else (including a cancelled card or a mixed change) is deliberately treated as unknown.
/// </summary>
public enum AdviceChangeCause
{
    Unknown,
    TeammateCard,
}

/// <summary>
/// Local-only state machine connecting inference requests, their replies and skipped observations.
/// It does not know about Godot or the wire protocol. A request starts a new generation; a skipped change can
/// only mark that generation stale. Replies bind by generation and can never turn a stale generation fresh again.
/// </summary>
public sealed class AdviceFreshnessTracker
{
    private long _generation;

    public AdviceFreshness Freshness { get; private set; } = AdviceFreshness.None;

    public long Generation => _generation;

    /// <summary>True when an answer exists in the current generation, even if it is no longer current.</summary>
    public bool HasAnswerGeneration => Freshness is AdviceFreshness.Pending or AdviceFreshness.Fresh or AdviceFreshness.Stale;

    public bool IsStale => Freshness == AdviceFreshness.Stale;

    public long BeginRequest()
    {
        _generation++;
        Freshness = AdviceFreshness.Pending;
        return _generation;
    }

    /// <summary>Keep the current generation's answer (or in-flight request), but stop presenting it as current.</summary>
    public void MarkStale()
    {
        if (Freshness is AdviceFreshness.Pending or AdviceFreshness.Fresh)
        {
            Freshness = AdviceFreshness.Stale;
        }
    }

    /// <summary>
    /// Bind a reply. A reply for an older generation is rejected. A reply still arriving for a request that
    /// preceded a skipped teammate card is accepted as data, but remains stale.
    /// </summary>
    public bool AcceptReply(long generation)
    {
        if (generation != _generation || Freshness == AdviceFreshness.None)
        {
            return false;
        }
        if (Freshness == AdviceFreshness.Pending)
        {
            Freshness = AdviceFreshness.Fresh;
        }
        return true;
    }

    public void FailCurrent()
    {
        Freshness = AdviceFreshness.None;
    }

    public void Clear()
    {
        _generation++;
        Freshness = AdviceFreshness.None;
    }
}

/// <summary>Pure decision for whether one changed observation needs a new inference request.</summary>
public static class AdviceRecomputePolicy
{
    /// <summary>
    /// Entering game Busy because a teammate card is resolving is not a new local prompt. When the switch is off,
    /// an existing local Ask snapshot may cross that busy interval; local input or an ambiguous window forbids it.
    /// </summary>
    public static bool PreserveAcrossBusy(
        bool recomputeEnabled,
        bool multiplayerAdvice,
        bool priorLocalAsk,
        bool hasAdviceGeneration,
        bool localInputPending,
        bool localSignatureAvailable,
        bool positiveTeammateWindow)
    {
        return !recomputeEnabled
            && multiplayerAdvice
            && priorLocalAsk
            && hasAdviceGeneration
            && !localInputPending
            && localSignatureAvailable
            && positiveTeammateWindow;
    }

    public static bool Suppress(
        bool recomputeEnabled,
        bool multiplayerAdvice,
        bool localAsk,
        bool mapPeek,
        bool localInputPending,
        AdviceChangeCause cause,
        bool localRelevantStateUnchanged,
        bool haveAdviceGeneration)
    {
        return !recomputeEnabled
            && multiplayerAdvice
            && localAsk
            && !mapPeek
            && !localInputPending
            && cause == AdviceChangeCause.TeammateCard
            && localRelevantStateUnchanged
            && haveAdviceGeneration;
    }
}
