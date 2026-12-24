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
        read = ledger;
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
    ///     Returns <paramref name="trails"/> with a line for what the hit <paramref name="request"/> asks
    ///     for did to the creature, if it did anything. A hit that changed nothing still shows, and one
    ///     for nothing, as from Doubt, doesn't.
    /// </summary>
    internal Trails Record(Trails trails, DamageRequest request, RoundStep step, Ledger before, Ledger after)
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
                HpModifiers = Modifier.Totals(
                    hpLosses.SelectMany(l => modifiers.OfHpLost(request, l.Receiver, l.Amount, l.Phase, read!))
                ),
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
        ReceiptWriter writer = new(start, trails, shown);
        int seen = 0;

        foreach ((Trail trail, double weight) in trails)
        {
            if (ForecastRun.PauseAt(seen++))
                yield return null;

            writer.Add(trail, weight / total);
        }

        Receipt = writer.Finish(!HpOutcome.IsCertain(total));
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
