using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     Forecasts Beacon of Hope: when its owner gains block in their own side's turn, every other
///     living player gains half of it, provided the half is at least one. A player who gains block
///     this way, and has a Beacon of their own, shares half of that in turn, to everyone but
///     themselves. No Beacon shares again until its own sharing is done.
/// </summary>
/// <remarks>
///     The game halves the exact amount and rounds only as block lands, so this works out the whole
///     chain at once.
/// </remarks>
public sealed class BeaconReader : IReactiveReader
{
    private readonly string beacon;
    private readonly TurnEffects effects;
    private readonly ITurnStages stages;

    /// <summary>
    ///     Creates a reader for the power <paramref name="beacon"/> names.
    /// </summary>
    public BeaconReader(string beacon, ITurnStages stages, TurnEffects effects)
    {
        this.beacon = beacon;
        this.stages = stages;
        this.effects = effects;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        if (change is not BlockGained
            {
                Shared: false,
            } gained
            || ledger[gained.Creature].Side != Side.Player
            || !step.IsTurnOf(Side.Player)
            || ledger[gained.Creature].PowerAmount(beacon) <= 0)
            return [];

        List<ForecastEffect> shares = [];
        Share(gained.Creature, gained.Amount, [], ledger, shares);
        return shares;
    }

    private void Share(
        CreatureId giver,
        decimal amount,
        HashSet<CreatureId> sharing,
        Ledger ledger,
        List<ForecastEffect> shares
    )
    {
        decimal half = amount * 0.5m;
        if (half < 1m || ledger[giver].PowerAmount(beacon) <= 0 || !sharing.Add(giver))
            return;

        foreach (CreatureState other in ledger.Alive(ledger[giver].Side).Where(c => c.OwnerId is null && c.Id != giver))
        {
            shares.Add(effects.Block(other.Id, half, beacon, true));
            Share(other.Id, stages.ModifyBlock(other.Id, half, ledger), sharing, ledger, shares);
        }

        sharing.Remove(giver);
    }
}

/// <summary>
///     Forecasts Juggernaut, which hits a random enemy each time its owner gains block.
/// </summary>
public sealed class JuggernautReader : IReactiveReader
{
    private readonly TurnEffects effects;
    private readonly string juggernaut;

    /// <summary>
    ///     Creates a reader for the power <paramref name="juggernaut"/> names.
    /// </summary>
    public JuggernautReader(string juggernaut, TurnEffects effects)
    {
        this.juggernaut = juggernaut;
        this.effects = effects;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is BlockGained gained && ledger[gained.Creature].PowerAmount(juggernaut) is var amount and > 0
            ? [effects.HitRandom(gained.Creature, amount, juggernaut)]
            : [];
    }
}

/// <summary>
///     Forecasts Inferno, which hits every enemy each time its owner loses HP in their own side's turn
///     and lives.
/// </summary>
public sealed class InfernoReader : IReactiveReader
{
    private readonly TurnEffects effects;
    private readonly string inferno;

    /// <summary>
    ///     Creates a reader for the power <paramref name="inferno"/> names.
    /// </summary>
    public InfernoReader(string inferno, TurnEffects effects)
    {
        this.inferno = inferno;
        this.effects = effects;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is HpLost lost
            && ledger[lost.Creature].PowerAmount(inferno) is var amount and > 0
            && step.IsTurnOf(ledger[lost.Creature].Side)
                ? [effects.HitAll(lost.Creature, amount, inferno)]
                : [];
    }
}

/// <summary>
///     Forecasts Necro Mastery, which hits every enemy for its amount times each HP its owner's summon
///     loses.
/// </summary>
public sealed class NecroMasteryReader : IReactiveReader
{
    private readonly TurnEffects effects;
    private readonly Func<CreatureId, bool> isOsty;
    private readonly string necroMastery;

    /// <summary>
    ///     Creates a reader for the power <paramref name="necroMastery"/> names. <paramref name="isOsty"/>
    ///     tells the summon it counts from the others.
    /// </summary>
    public NecroMasteryReader(string necroMastery, Func<CreatureId, bool> isOsty, TurnEffects effects)
    {
        this.necroMastery = necroMastery;
        this.isOsty = isOsty;
        this.effects = effects;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is HpLost lost
            && ledger[lost.Creature].OwnerId is
                { } owner
            && ledger[owner].PowerAmount(necroMastery) is var amount and > 0
            && isOsty(lost.Creature)
                ?
                [
                    effects.HitAll(
                        owner,
                        lost.Amount * amount,
                        necroMastery,
                        DamageFlags.Unblockable | DamageFlags.Unpowered
                    ),
                ]
                : [];
    }
}

/// <summary>
///     Forecasts The Gambit, which kills its owner when an attack costs them any HP. It is gone by
///     then, so one who comes back is rid of it.
/// </summary>
public sealed class GambitReader : IReactiveReader
{
    private readonly string gambit;

    /// <summary>
    ///     Creates a reader for the power <paramref name="gambit"/> names.
    /// </summary>
    public GambitReader(string gambit)
    {
        this.gambit = gambit;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is HitLanded
            {
                IsPoweredAttack: true, HpLost: > 0,
            } hit
            && ledger[hit.Creature].PowerAmount(gambit) is var amount and > 0
                ? [new ChangePower(hit.Creature, gambit, -amount) { Removes = true }, new Kill(hit.Creature, gambit)]
                : [];
    }
}

/// <summary>
///     Forecasts Self-Forming Clay, which gives its owner a power that keeps block for the next turn
///     each time they lose HP.
/// </summary>
public sealed class ClayReader : IReactiveReader
{
    private readonly Func<CreatureId, int> block;
    private readonly string clay;

    /// <summary>
    ///     Creates a reader for the power <paramref name="clay"/> names. <paramref name="block"/> returns
    ///     how much of it a creature gains, or 0 without the relic.
    /// </summary>
    public ClayReader(string clay, Func<CreatureId, int> block)
    {
        this.clay = clay;
        this.block = block;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is HpLost && ledger[change.Creature].IsAlive && block(change.Creature) is var amount and > 0
            ? [new ChangePower(change.Creature, clay, amount) { Applier = change.Creature }]
            : [];
    }
}

/// <summary>
///     Forecasts a sleeping creature that loses HP: Asleep goes at once, and Slumber drops by one. A
///     creature that wakes loses its Plating before its turn ends.
/// </summary>
public sealed class SleepReader : IReactiveReader
{
    private readonly string plating;
    private readonly string sleep;
    private readonly bool wakesAtOnce;

    /// <summary>
    ///     Creates a reader for the sleep power <paramref name="sleep"/> names.
    ///     <paramref name="wakesAtOnce"/> tells Asleep from Slumber.
    /// </summary>
    public SleepReader(string sleep, string plating, bool wakesAtOnce)
    {
        this.sleep = sleep;
        this.plating = plating;
        this.wakesAtOnce = wakesAtOnce;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is HpLost
            && ledger[change.Creature] is
            {
                IsAlive: true,
            } owner
            && owner.PowerAmount(sleep) is var amount and > 0
                ? Wake(owner, amount)
                : [];
    }

    private IEnumerable<ForecastEffect> Wake(CreatureState owner, int amount)
    {
        int lost = wakesAtOnce ? amount : 1;
        yield return new ChangePower(owner.Id, sleep, -lost) { Removes = wakesAtOnce };

        if (lost == amount)
            yield return new ChangePower(owner.Id, plating, -owner.PowerAmount(plating)) { Removes = true };
    }
}

/// <summary>
///     Forecasts the powers that hurt whoever attacks their owner: Thorns, and, while the owner lives
///     through the hit, Flame Barrier for its amount and Reflect for the damage the owner blocked.
///     Thorns acts before the attack goes on to the next creature, and the others once it is over.
/// </summary>
public sealed class RetaliationReader : IReactiveReader
{
    private readonly TurnEffects effects;
    private readonly string flameBarrier;
    private readonly string reflect;
    private readonly string thorns;

    /// <summary>
    ///     Creates a reader for the powers with the given identifiers.
    /// </summary>
    public RetaliationReader(string thorns, string flameBarrier, string reflect, TurnEffects effects)
    {
        this.thorns = thorns;
        this.flameBarrier = flameBarrier;
        this.reflect = reflect;
        this.effects = effects;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return change is HitLanded
        {
            Dealer:
            { } dealer,
            IsPoweredAttack: true,
        } hit
            ? Answers(hit, dealer, ledger)
            : [];
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> ReactAhead(DamageRequest hit, Ledger ledger)
    {
        return hit is
        {
            Dealer:
            { } dealer,
            IsPoweredAttack: true,
        }
            ? Prick(hit.Target, dealer, ledger)
            : [];
    }

    private IEnumerable<ForecastEffect> Prick(CreatureId owner, CreatureId dealer, Ledger ledger)
    {
        int spikes = ledger[owner].PowerAmount(thorns);
        return spikes > 0 ? [effects.HitBack(owner, dealer, spikes, thorns)] : [];
    }

    private IEnumerable<ForecastEffect> Answers(HitLanded hit, CreatureId dealer, Ledger ledger)
    {
        CreatureState owner = ledger[hit.Creature];

        if (!hit.IsAnsweredAhead)
        {
            foreach (ForecastEffect effect in Prick(hit.Creature, dealer, ledger))
                yield return effect;
        }

        if (!owner.IsAlive)
            yield break;

        if (owner.PowerAmount(flameBarrier) is var flames and > 0)
            yield return effects.HitBack(owner.Id, dealer, flames, flameBarrier);

        if (owner.PowerAmount(reflect) > 0 && hit.Blocked > 0)
            yield return effects.HitBack(owner.Id, dealer, hit.Blocked, reflect);
    }
}
