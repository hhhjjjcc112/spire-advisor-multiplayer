using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Runs;
using SpireHost.Driver;

namespace SpireAdvisor.Game;

/// <summary>
/// A deliberately conservative snapshot of what the local player's decision depends on. It includes the offered
/// actions, local private resources and the local character's own state. It excludes the enemies' HP/block/intent
/// and other seats' state unless those change what the local player may legally do. That exclusion is what lets an
/// ally's ordinary card play leave the previous advice usable when the user turns automatic recalculation off.
///
/// Equality is exact on this canonical representation (no probabilistic hash-only gate). If capture fails or a
/// new decision type is not represented, the caller treats it as changed and recomputes.
/// </summary>
public sealed class LocalDecisionSignature : IEquatable<LocalDecisionSignature>
{
    private sealed class ObjectIdentity
    {
        public readonly long Value;

        public ObjectIdentity(long value)
        {
            Value = value;
        }
    }

    private static readonly ConditionalWeakTable<object, ObjectIdentity> s_objectIds =
        new ConditionalWeakTable<object, ObjectIdentity>();
    private static long s_nextObjectId;
    private readonly string _value;

    private LocalDecisionSignature(string value)
    {
        _value = value;
    }

    public bool Equals(LocalDecisionSignature? other) =>
        other != null && string.Equals(_value, other._value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is LocalDecisionSignature other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_value);

    public override string ToString() => _value;

    /// <summary>
    /// Exact stable identity for a live model instance. RuntimeHelpers.GetHashCode may collide, which is not an
    /// acceptable failure mode for a gate that can skip inference; a weak table assigns a unique monotonic id.
    /// </summary>
    private static long ObjectId(object value) =>
        s_objectIds.GetValue(value, _ => new ObjectIdentity(Interlocked.Increment(ref s_nextObjectId))).Value;

    public static LocalDecisionSignature? Capture(Decision d)
    {
        try
        {
            RunState? run = d.Episode?.Run;
            if (run == null)
            {
                return null;
            }
            Player? me = LocalSeat.Me(run);
            if (me == null)
            {
                return null;
            }
            StringBuilder s = new StringBuilder(768);
            AppendDecision(s, d);
            AppendPlayer(s, me);
            return new LocalDecisionSignature(s.ToString());
        }
        catch
        {
            return null;
        }
    }

    private static void AppendDecision(StringBuilder s, Decision d)
    {
        s.Append("decision|").Append((int)d.Kind).Append('|').Append(d.SubKind).Append('|').Append(d.ActingSeat)
            .Append('|').Append(d.SeatMask).Append('|').Append(d.VerbMask).Append('|').Append(d.Actions.Count).Append('|');
        for (int i = 0; i < d.Actions.Count; i++)
        {
            LegalAction a = d.Actions[i];
            s.Append((int)a.Verb).Append(',').Append(a.Seat).Append(',')
                .Append((int)a.Source.Kind).Append(':').Append(a.Source.Index).Append(',')
                .Append((int)a.Target.Kind).Append(':').Append(a.Target.Index).Append(',')
                .Append(a.Aux).Append(',').Append((int)a.Flags).Append(';');
        }
        s.Append("|context|");
        if (d.Context is CardSelectContext select)
        {
            s.Append(select.Kind).Append(',').Append(select.MinSelect).Append(',').Append(select.MaxSelect)
                .Append(',').Append(select.Cancelable ? 1 : 0).Append(',').Append(select.CanSkip ? 1 : 0)
                .Append(',').Append(select.RequireManualConfirmation ? 1 : 0).Append('|');
            for (int i = 0; i < select.Options.Count; i++)
            {
                CardModel c = select.Options[i];
                s.Append(CardKey(c));
                if (select.OptionCounts != null && i < select.OptionCounts.Count)
                {
                    s.Append('x').Append(select.OptionCounts[i]);
                }
                s.Append(';');
            }
            s.Append("|picked|").Append(select.Picked.Count).Append(';');
            for (int i = 0; i < select.Picked.Count; i++)
            {
                s.Append(CardKey(select.Picked[i])).Append(';');
            }
        }
        else
        {
            s.Append(d.Context?.GetType().FullName ?? "-");
        }
        s.Append("||");
    }

    private static void AppendPlayer(StringBuilder s, Player p)
    {
        s.Append("player|").Append(p.NetId).Append('|').Append(p.Gold).Append('|').Append(p.MaxEnergy).Append('|')
            .Append(p.MaxPotionCount).Append('|').Append(p.Character?.Id?.Entry ?? "?").Append('|');
        Creature creature = p.Creature;
        s.Append("creature|").Append(creature.CurrentHp).Append('|').Append(creature.MaxHp).Append('|')
            .Append(creature.Block).Append('|').Append(creature.IsAlive ? 1 : 0).Append('|');
        IReadOnlyList<PowerModel> powers = creature.Powers;
        s.Append("powers|").Append(powers.Count).Append(';');
        for (int i = 0; i < powers.Count; i++)
        {
            PowerModel power = powers[i];
            s.Append(power.Id?.Entry ?? "?").Append(',').Append(power.Amount).Append(',')
                .Append(power.DisplayAmount).Append(',').Append((int)power.StackType).Append(';');
        }
        s.Append("|relics|");
        IReadOnlyList<RelicModel> relics = p.Relics;
        for (int i = 0; i < relics.Count; i++)
        {
            RelicModel relic = relics[i];
            s.Append(relic.Id?.Entry ?? "?").Append(',').Append(relic.ShowCounter ? relic.DisplayAmount : 0).Append(';');
        }
        s.Append("|potions|");
        IReadOnlyList<PotionModel?> potions = p.PotionSlots;
        for (int i = 0; i < potions.Count; i++)
        {
            s.Append(potions[i]?.Id?.Entry ?? "-").Append(';');
        }

        PlayerCombatState? pcs = p.PlayerCombatState;
        s.Append("|combat|");
        if (pcs == null)
        {
            s.Append('-');
            return;
        }
        s.Append(pcs.Energy).Append('|').Append(pcs.Stars).Append('|').Append(pcs.TurnNumber).Append('|')
            .Append((int)pcs.Phase).Append('|');
        s.Append("orbs|").Append(pcs.OrbQueue.Capacity).Append(';');
        for (int i = 0; i < pcs.OrbQueue.Orbs.Count; i++)
        {
            OrbModel orb = pcs.OrbQueue.Orbs[i];
            s.Append(orb.Id?.Entry ?? "?").Append(',').Append(ObjectId(orb)).Append(';');
        }
        AppendPile(s, "hand", pcs.Hand);
        AppendPile(s, "draw", pcs.DrawPile);
        AppendPile(s, "discard", pcs.DiscardPile);
        AppendPile(s, "exhaust", pcs.ExhaustPile);
    }

    private static void AppendPile(StringBuilder s, string name, CardPile pile)
    {
        IReadOnlyList<CardModel> cards = pile.Cards;
        s.Append(name).Append('|').Append(cards.Count).Append(';');
        for (int i = 0; i < cards.Count; i++)
        {
            s.Append(CardKey(cards[i])).Append(';');
        }
    }

    private static string CardKey(CardModel card)
    {
        int cost;
        try
        {
            cost = card.EnergyCost.CostsX ? -2 : card.EnergyCost.GetWithModifiers(CostModifiers.Local);
        }
        catch
        {
            cost = int.MinValue;
        }
        return (card.Id?.Entry ?? "?")
            + "," + (card.IsUpgraded ? 1 : 0)
            + "," + cost
            + "," + (card.Pile?.Type.ToString() ?? "-")
            + "," + ObjectId(card).ToString(CultureInfo.InvariantCulture);
    }
}
