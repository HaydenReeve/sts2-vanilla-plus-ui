using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     Writes one creature's receipt while one forecast runs. The forecast's
///     <see cref="DamageResolver"/> reads the game through this, which passes every stage on and notes
///     what the hit in progress asked.
/// </summary>
public sealed class ReceiptRecorder : IDamageStages
{
    private readonly List<(CreatureId Receiver, decimal Amount, HpLossPhase Phase)> hpLosses = new();
    private readonly IModifierReader modifiers;
    private readonly IDamageStages stages;

    /// <summary>
    ///     The state the hit in progress reads. A hit after the creature's death reads it as alive.
    /// </summary>
    private Ledger? read;

    /// <summary>
    ///     The creature that took damage of the hit in progress in place of its target.
    /// </summary>
    private CreatureId? standIn;

    /// <summary>
    ///     The finished receipt, or <see langword="null"/> until the forecast finishes.
    /// </summary>
    internal Receipt? Receipt { get; private set; }

    internal CreatureId Creature { get; }

    /// <summary>
    ///     Creates a recorder for one forecast, over the game's damage stages and what it tells about its
    ///     modifiers.
    /// </summary>
    public ReceiptRecorder(CreatureId creature, IDamageStages stages, IModifierReader modifiers)
    {
        Creature = creature;
        this.stages = stages;
        this.modifiers = modifiers;
    }

    /// <inheritdoc/>
    public decimal ModifyDamage(DamageRequest request, Ledger ledger)
    {
        hpLosses.Clear();
        standIn = null;
        read = ledger;
        return stages.ModifyDamage(request, ledger);
    }

    /// <inheritdoc/>
    public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger)
    {
        CreatureId? shield = stages.RedirectBeforeBlock(request, amount, ledger);
        if (amount >= 1m)
            standIn = shield;

        return shield;
    }

    /// <inheritdoc/>
    public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
    {
        CreatureId receiver = stages.RedirectUnblocked(request, amount, ledger);
        if (amount >= 1m && receiver != request.Target)
            standIn = receiver;

        return receiver;
    }

    /// <inheritdoc/>
    public decimal ModifyHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        HpLossPhase phase,
        Ledger ledger,
        out IReadOnlyList<PowerRef> modifiers
    )
    {
        hpLosses.Add((receiver, amount, phase));
        return stages.ModifyHpLost(request, receiver, amount, phase, ledger, out modifiers);
    }

    /// <summary>
    ///     Returns <paramref name="trails"/> with a line for what the hit <paramref name="request"/> asks
    ///     for did to the creature, if it did anything. A hit that changed nothing still shows, and one
    ///     for nothing, as from Doubt, doesn't.
    /// </summary>
    internal Trails Record(
        Trails trails,
        DamageRequest request,
        RoundStep step,
        Ledger before,
        Ledger after,
        IEnumerable<LedgerEvent> events
    )
    {
        CreatureState was = before[Creature];
        CreatureState now = after[Creature];
        if (!(was.IsAlive && HasChanged(was, now)) && (request.Target != Creature || request.Amount <= 0m))
            return trails;

        ReceiptLine line = Line(ReceiptEvent.Hit, request.Source, request.Amount, step, was, now);
        return trails.With(
            line with
            {
                Dealer = request.Dealer,
                Modifiers = modifiers.OfDamage(request, read!),
                HpModifiers = Totals(
                    hpLosses.SelectMany(l => modifiers.OfHpLost(request, l.Receiver, l.Amount, l.Phase, read!))
                ),
                TimesAfterDeath = was.IsAlive ? 0 : 1,
                SharedWith = request.Target != Creature
                    ? request.Target
                    : standIn ?? events.FirstOrDefault(e => e is BlockLost && e.Creature != Creature)?.Creature,
            }
        );
    }

    /// <summary>
    ///     Returns <paramref name="trails"/> with a line for what any other <paramref name="effect"/> did
    ///     to the creature. A heal that found no room still shows.
    /// </summary>
    internal Trails Record(Trails trails, ForecastEffect effect, RoundStep step, Ledger before, Ledger after)
    {
        CreatureState was = before[Creature];
        CreatureState now = after[Creature];
        if (!HasChanged(was, now)
            && !(effect is Heal
                {
                    Amount: > 0,
                } full
                && full.Target == Creature
                && was.IsAlive))
            return trails;

        return trails.With(
            effect switch
            {
                GainBlock
                    {
                        Unmodified:
                        { } unmodified,
                    } gain => Line(ReceiptEvent.BlockGained, gain.Source, unmodified, step, was, now) with
                    {
                        Modifiers = modifiers.OfBlock(Creature, unmodified, before),
                    },
                GainBlock gain => Line(ReceiptEvent.BlockGained, gain.Source, gain.Amount, step, was, now),
                Heal heal => Line(ReceiptEvent.Healed, heal.Source, heal.Amount, step, was, now),
                GainMaxHp more => Line(ReceiptEvent.Healed, more.Source, more.Amount, step, was, now),
                SetMaxHp => Line(ReceiptEvent.Hit, null, was.Hp - now.Hp, step, was, now),
                Kill kill => Line(ReceiptEvent.Killed, kill.Source, 0m, step, was, now),
                ClearBlock => Line(ReceiptEvent.BlockCleared, null, 0m, step, was, now),
                _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, "The receipt has no line for this."),
            }
        );
    }

    /// <summary>
    ///     Writes the receipt of the outcome <paramref name="shown"/> into <see cref="Receipt"/>, and
    ///     pauses as the forecast does.
    /// </summary>
    internal IEnumerator Write(CreatureState start, IReadOnlyList<Branch> outcomes, HpOutcome shown)
    {
        Dictionary<Trail, double> trails = new();

        for (int i = 0; i < outcomes.Count; i++)
        {
            if (ForecastRun.PauseAt(i))
                yield return null;

            outcomes[i].Trails!.Add(trails, outcomes[i].Probability);
        }

        double total = trails.Values.Sum();
        List<Trail> ways = trails
            .Where(t => (t.Key.Lines.LastOrDefault()?.HpAfter ?? start.Hp) == shown.Hp)
            .OrderByDescending(t => t.Value)
            .Select(t => t.Key)
            .ToList();
        History bar = new([.. shown.HpLosses], shown.BlockArriving, shown.Overkill, 1d);
        Trail told = ways.Find(w => w.Breakdown().HasBreakdownOf(bar)) ?? ways[0];
        ILookup<ReceiptLine, ReceiptLine> toldThings = told.Lines.ToLookup(l => l, SameThing.Rule);
        List<ReceiptLine> lines = Joined(told.Lines);
        // How many times the same thing must happen for the round to have each line.
        int[] needed = lines
            .Select((line, i) => lines.Take(i + 1).Where(l => SameThing.Rule.Equals(l, line)).Sum(l => l.Times))
            .ToArray();
        // The last line of each line's moment, which holds the HP and block the moment ends on.
        ReceiptLine[] ends = lines.Select(line => lines.Last(l => l.Moment == line.Moment)).ToArray();
        Dictionary<ReceiptLine, (ReceiptLine Line, double Chance, double Best)> others = new(SameThing.Rule);
        int seen = 0;

        foreach ((Trail trail, double weight) in trails)
        {
            if (ForecastRun.PauseAt(seen++))
                yield return null;

            double chance = weight / total;
            ILookup<ReceiptLine, ReceiptLine> things = trail.Lines.ToLookup(l => l, SameThing.Rule);

            for (int i = 0; i < lines.Count; i++)
            {
                ReceiptLine line = lines[i];
                ReceiptLine? last = trail.Lines.LastOrDefault(l => l.Moment <= line.Moment);
                lines[i] = line with
                {
                    Chance = things[line].Count() >= needed[i] ? line.Chance + chance : line.Chance,
                    HpCertain = line.HpCertain && (last?.HpAfter ?? start.Hp) == ends[i].HpAfter,
                    BlockCertain = line.BlockCertain && (last?.BlockAfter ?? start.Block) == ends[i].BlockAfter,
                };
            }

            foreach (IGrouping<ReceiptLine, ReceiptLine> thing in things)
            {
                List<ReceiptLine> more = thing.Skip(toldThings[thing.Key].Count()).ToList();
                if (more.Count == 0)
                    continue;

                (ReceiptLine? line, double sum, double best) = others.GetValueOrDefault(thing.Key);
                others[thing.Key] = chance > best
                    ? (more.Aggregate(Join), sum + chance, chance)
                    : (line!, sum + chance, best);
            }
        }

        Receipt = new Receipt(
            start.Hp,
            start.Block,
            lines,
            others.Values.OrderByDescending(o => o.Chance).Select(o => o.Line with { Chance = o.Chance }).ToList(),
            !HpOutcome.IsCertain(total)
        );
    }

    /// <summary>
    ///     Returns <paramref name="lines"/> with each run of the same thing as one line, ready to add up
    ///     the chances of.
    /// </summary>
    private static List<ReceiptLine> Joined(IEnumerable<ReceiptLine> lines)
    {
        List<ReceiptLine> joined = [];

        foreach (ReceiptLine line in lines)
        {
            if (joined is [.., { } last] && SameThing.Rule.Equals(last, line))
                joined[^1] = Join(last, line);
            else
                joined.Add(line with { Chance = 0d, HpCertain = true, BlockCertain = true });
        }

        return joined;
    }

    private static ReceiptLine Join(ReceiptLine first, ReceiptLine next)
    {
        return first with
        {
            Times = first.Times + next.Times,
            HpChange = first.HpChange + next.HpChange,
            BlockChange = first.BlockChange + next.BlockChange,
            TimesAfterDeath = first.TimesAfterDeath + next.TimesAfterDeath,
            Overkill = first.Overkill + next.Overkill,
            HpAfter = next.HpAfter,
            BlockAfter = next.BlockAfter,
            HpModifiers = Totals(first.HpModifiers.Concat(next.HpModifiers)),
            SharedWith = first.SharedWith ?? next.SharedWith,
        };
    }

    /// <summary>
    ///     Returns one modifier for each source in <paramref name="modifiers"/>, with its shares added up.
    /// </summary>
    private static List<Modifier> Totals(IEnumerable<Modifier> modifiers)
    {
        return modifiers.GroupBy(m => m.Source).Select(m => new Modifier(m.Key, m.Sum(e => e.Share))).ToList();
    }

    private static ReceiptMoment MomentOf(RoundStep step)
    {
        return step switch
        {
            < RoundStep.EnemyTurnStartBefore => ReceiptMoment.PlayerTurnEnd,
            < RoundStep.EnemyActions => ReceiptMoment.EnemyTurnStart,
            RoundStep.EnemyActions => ReceiptMoment.EnemyActions,
            < RoundStep.PlayerTurnStartBefore => ReceiptMoment.EnemyTurnEnd,
            _ => ReceiptMoment.PlayerTurnStart,
        };
    }

    private static bool HasChanged(CreatureState was, CreatureState now)
    {
        return was.Hp != now.Hp || was.Block != now.Block;
    }

    private static ReceiptLine Line(
        ReceiptEvent happened,
        string? source,
        decimal amount,
        RoundStep step,
        CreatureState was,
        CreatureState now
    )
    {
        return new ReceiptLine(MomentOf(step), happened, source, (int)amount)
        {
            HpChange = now.Hp - was.Hp,
            BlockChange = now.Block - was.Block,
            HpAfter = now.Hp,
            BlockAfter = now.Block,
            // The effect adds the same to every history the creature has.
            Overkill = now.Histories[0].Overkill - was.Histories[0].Overkill,
        };
    }
}
