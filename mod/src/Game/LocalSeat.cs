using System;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;

namespace SpireAdvisor.Game;

/// <summary>
/// Resolves which player this game client controls. In a co-op run the local client only ever acts for its own
/// seat; <see cref="LocalContext.NetId"/> identifies that player, and its index in <see cref="RunState.Players"/>
/// is the seat id used by the observation encoder and callbacks.
/// </summary>
public static class LocalSeat
{
    /// <summary>The local player, or null when no local seat can be resolved (multiplayer lobby not bound, teardown).</summary>
    public static Player? Me(RunState? run)
    {
        if (run == null || run.Players.Count == 0)
        {
            return null;
        }
        try
        {
            Player? me = LocalContext.GetMe(run);
            if (me != null)
            {
                return me;
            }
        }
        catch
        {
            // LocalContext can throw while a run is being torn down (no NetId bound).
        }
        try
        {
            if (LocalContext.NetId is ulong netId)
            {
                for (int i = 0; i < run.Players.Count; i++)
                {
                    if (run.Players[i].NetId == netId)
                    {
                        return run.Players[i];
                    }
                }
            }
        }
        catch
        {
        }
        // Single-seat runs have no ambiguity; fall back to the only player. Multiplayer stays unresolved.
        return run.Players.Count == 1 ? run.Players[0] : null;
    }

    /// <summary>The local seat index in <see cref="RunState.Players"/>, or -1 when it cannot be resolved.</summary>
    public static int Index(RunState? run)
    {
        if (run == null || run.Players.Count == 0)
        {
            return -1;
        }
        Player? me = Me(run);
        if (me == null)
        {
            return -1;
        }
        try
        {
            int seat = run.GetPlayerSlotIndex(me);
            if (seat >= 0 && seat < run.Players.Count)
            {
                return seat;
            }
        }
        catch
        {
        }
        for (int i = 0; i < run.Players.Count; i++)
        {
            if (ReferenceEquals(run.Players[i], me) || run.Players[i].NetId == me.NetId)
            {
                return i;
            }
        }
        return run.Players.Count == 1 && ReferenceEquals(run.Players[0], me) ? 0 : -1;
    }

    public static bool IsCoop(RunState? run) => run != null && run.Players.Count > 1;
}
