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
        return stages.ModifyDamage(request, ledger);
    }

    /// <inheritdoc/>
    public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger)
    {
        return stages.RedirectBeforeBlock(request, amount, ledger);
    }

    /// <inheritdoc/>
    public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
    {
        return stages.RedirectUnblocked(request, amount, ledger);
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
    ///     Returns <paramref name="applied"/>, the branch that <paramref name="effect"/> and its
    ///     <paramref name="events"/> left at <paramref name="step"/>, with a line for what it did to the
    ///     creature.
    /// </summary>
    internal Branch Record(
        Branch applied,
        ForecastEffect effect,
        RoundStep step,
        Ledger before,
        IReadOnlyList<LedgerEvent> events
    )
    {
        CreatureState was = before[Creature];
        CreatureState now = applied.Ledger[Creature];
        bool changed = was.Hp != now.Hp || was.Block != now.Block;
        // A hit or a heal that changed nothing still shows. One for nothing, as from Doubt, doesn't.
        bool aimedHere = effect is Hit { Request.Amount: > 0m } hit && hit.Request.Target == Creature
            || effect is Heal { Amount: > 0 } heal && heal.Target == Creature;
        if (!was.IsAlive || !(changed || aimedHere))
            return applied;

        return applied with { Trails = applied.Trails!.With(Line(MomentOf(step), effect, was, now, before, events)) };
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
        Trail told = trails
            .Where(t => (t.Key.Lines.LastOrDefault()?.HpAfter ?? start.Hp) == shown.Hp)
            .OrderByDescending(t => Costs(t.Key, shown.HpLosses))
            .ThenByDescending(t => t.Value)
            .First()
            .Key;

        // How many times each line's like must happen for the round to have the line.
        int[] needed = told.Lines.Select((line, i) => TimesLike(line, told.Lines.Take(i + 1))).ToArray();
        double[] chances = new double[told.Lines.Length];
        HashSet<(ReceiptMoment, ReceiptEvent, string?, CreatureId?)> toldCauses = [.. told.Lines.Select(Cause)];
        Dictionary<(ReceiptMoment, ReceiptEvent, string?, CreatureId?), (ReceiptLine Line, double Chance, double Best)>
            others = new();
        int read = 0;

        foreach ((Trail trail, double chance) in trails)
        {
            if (ForecastRun.PauseAt(read++))
                yield return null;

            for (int i = 0; i < chances.Length; i++)
            {
                if (TimesLike(told.Lines[i], trail.Lines) >= needed[i])
                    chances[i] += chance;
            }

            foreach (ReceiptLine line in trail.Lines.DistinctBy(Cause).Where(l => !toldCauses.Contains(Cause(l))))
            {
                (ReceiptLine Line, double Chance, double Best) other = others.GetValueOrDefault(Cause(line));
                others[Cause(line)] = chance > other.Best
                    ? (line, other.Chance + chance, chance)
                    : other with { Chance = other.Chance + chance };
            }
        }

        Receipt = new Receipt(
            start.Hp,
            start.Block,
            told.Lines.Select((line, i) => line with { Chance = chances[i] / total }).ToList(),
            others
                .Values.OrderByDescending(o => o.Chance)
                .Select(o => o.Line with { Chance = o.Chance / total })
                .ToList(),
            !HpOutcome.IsCertain(total)
        );
    }

    /// <summary>
    ///     Whether each source costs as much HP over <paramref name="trail"/> as it does in
    ///     <paramref name="losses"/>.
    /// </summary>
    private static bool Costs(Trail trail, IReadOnlyList<HpLoss> losses)
    {
        return losses.All(loss => trail.Lines.Where(l => l.Source == loss.Source).Sum(l => -l.HpChange) == loss.Amount);
    }

    private static int TimesLike(ReceiptLine line, IEnumerable<ReceiptLine> lines)
    {
        return lines.Where(l => Trail.Alike(l, line)).Sum(l => l.Times);
    }

    private static (ReceiptMoment, ReceiptEvent, string?, CreatureId?) Cause(ReceiptLine line)
    {
        return (line.Moment, line.Event, line.Source, line.Dealer);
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

    private ReceiptLine Line(
        ReceiptMoment moment,
        ForecastEffect effect,
        CreatureState was,
        CreatureState now,
        Ledger before,
        IReadOnlyList<LedgerEvent> events
    )
    {
        (ReceiptEvent happened, string? source) = effect switch
        {
            Hit hit => (ReceiptEvent.Hit, hit.Request.Source),
            GainBlock gain => (ReceiptEvent.BlockGained, gain.Source),
            Heal heal => (ReceiptEvent.Healed, heal.Source),
            Kill kill => (ReceiptEvent.Killed, kill.Source),
            _ => (ReceiptEvent.BlockCleared, null),
        };
        ReceiptLine line = new(
            moment,
            happened,
            source,
            null,
            now.Hp - was.Hp,
            now.Block - was.Block,
            now.Hp,
            now.Block
        );
        return effect switch
        {
            Hit hit => Detailed(line, hit.Request, before, events),
            GainBlock
            {
                Unmodified:
                { } unmodified,
            } => line with { Amount = (int)unmodified, Modifiers = modifiers.OfBlock(Creature, unmodified, before) },
            GainBlock gain => line with { Amount = gain.Amount },
            Heal heal => line with { Amount = heal.Amount },
            _ => line,
        };
    }

    private ReceiptLine Detailed(
        ReceiptLine line,
        DamageRequest request,
        Ledger before,
        IReadOnlyList<LedgerEvent> events
    )
    {
        bool aimedHere = request.Target == Creature;
        return line with
        {
            Dealer = request.Dealer,
            Amount = (int)request.Amount,
            Modifiers = modifiers.OfDamage(request, before),
            // The stages before the redirect change the damage whoever then takes it. The ones after it change
            // what one creature takes.
            HpModifiers = hpLosses
                .Where(l => l.Phase == HpLossPhase.AfterUnblockedRedirect
                    ? l.Receiver == Creature
                    : aimedHere || line.HpChange < 0
                )
                .SelectMany(l => modifiers.OfHpLost(request, l.Receiver, l.Amount, l.Phase, before))
                .ToList(),
            SharedWith = events.FirstOrDefault(e => e is HpLost or BlockLost && e.Creature != Creature)?.Creature,
        };
    }
}
