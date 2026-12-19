using System;

namespace SpireAdvisor.Game;

public enum SelectionUiWaitDecision
{
    StillOpening,
    Quarantined,
}

/// <summary>
/// Pure grace-period state for one captured CardSelectCmd prompt. A task can stay incomplete after its
/// action was cancelled at combat end, leaving no screen to drive. Wait a few seconds for a real UI while
/// it is still opening, then quarantine the prompt so unrelated rewards/map decisions can proceed. If the
/// UI does show up later, NoteUiPresent restores the prompt for normal handling.
/// </summary>
public sealed class SelectionUiWaitPolicy
{
    public const ulong DefaultGraceMs = 3000;

    public SelectionUiWaitPolicy(ulong graceMs = DefaultGraceMs)
    {
        GraceMs = graceMs;
    }

    public ulong GraceMs { get; }
    public ulong? MissingUiSinceTicks { get; private set; }
    public bool Quarantined { get; private set; }

    public ulong MissingForMs(ulong nowTicks)
    {
        if (MissingUiSinceTicks is not ulong since)
        {
            return 0;
        }
        return nowTicks >= since ? nowTicks - since : 0;
    }

    public SelectionUiWaitDecision NoteUiMissing(ulong nowTicks)
    {
        if (Quarantined)
        {
            return SelectionUiWaitDecision.Quarantined;
        }
        MissingUiSinceTicks ??= nowTicks;
        if (MissingForMs(nowTicks) < GraceMs)
        {
            return SelectionUiWaitDecision.StillOpening;
        }
        Quarantined = true;
        return SelectionUiWaitDecision.Quarantined;
    }

    public void NoteUiPresent()
    {
        MissingUiSinceTicks = null;
        Quarantined = false;
    }

    public void Reset()
    {
        MissingUiSinceTicks = null;
        Quarantined = false;
    }
}
