using System;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SpireHost.Driver;

// The members of the host's RunContext / EpisodeCounters that the encoder reads, implemented for the real client.
// Per-seat host bookkeeping that a client does not keep degrades to safe "unknown" values.

/// <summary>Public win history (obs O3, GLOBAL 44-48): the host counts CombatManager.CombatWon; see SpireAdvisor.Game.WinHistory.</summary>
public sealed class EpisodeCounters
{
    public long CombatsWon;
    public int ElitesWon;
    public int BossesWon;
    public int LastWonRoomType = -1;
    public int LastWonTotalFloor = -1;
}

public sealed class RunContext
{
    public RunContext(RunState run, EpisodeCounters counters)
    {
        Run = run;
        Counters = counters;
    }

    public RunState Run { get; }

    public RunManager RunManager => RunManager.Instance;

    public EpisodeCounters Counters { get; }

    /// <summary>Public draw-pile position knowledge maintained by read-only Harmony hooks (DrawKnowledgeTracker).</summary>
    public DrawPileKnowledge DrawKnowledge { get; } = new DrawPileKnowledge();

    public bool IntentPerformed(Creature enemy) => SpireAdvisor.Game.IntentTracker.IntentPerformed(enemy);

    /// <summary>The local potion popup's view (another seat's queued potion is not visible on this client).</summary>
    public bool IsPotionQueued(PotionModel potion) => potion.IsQueued;

    public DecisionKind SeatScreen(int seat)
    {
        if (seat < 0 || seat >= Run.Players.Count)
        {
            return DecisionKind.None;
        }
        CombatManager? cm = CombatManager.Instance;
        if (cm != null && cm.IsInProgress)
        {
            return DecisionKind.Combat;
        }
        AbstractRoom? room = Run.CurrentRoom;
        if (room is MapRoom)
        {
            return DecisionKind.Map;
        }
        if (seat == SpireAdvisor.Game.LocalSeat.Index(Run) && NMapScreen.Instance?.IsOpen == true)
        {
            return DecisionKind.Map;
        }
        return room switch
        {
            EventRoom => DecisionKind.Event,
            MerchantRoom => DecisionKind.Shop,
            RestSiteRoom => DecisionKind.Rest,
            TreasureRoom => DecisionKind.Treasure,
            _ => DecisionKind.None,
        };
    }

    /// <summary>Votes / act-ready flags are host-only bookkeeping; this client does not keep them.</summary>
    public int SeatStatusBits(int seat) => 0;
}
