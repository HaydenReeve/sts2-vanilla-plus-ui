using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Lethal;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     The game's rules for the powers that act at a set point of their owner's turn. Each rule takes
///     the adapter's identifier for its power, and any amount the power declares apart from its
///     stacks.
/// </summary>
public sealed class PowerRules
{
    private readonly TurnEffects effects;

    /// <summary>
    ///     Creates the rules over <paramref name="effects"/>.
    /// </summary>
    public PowerRules(TurnEffects effects)
    {
        this.effects = effects;
    }

    /// <summary>
    ///     Plating gives its amount in block as its owner's turn ends, and drops by
    ///     <paramref name="drop"/> as the owner's turn starts. An enemy's Plating so drops before it gives
    ///     block, and a player's after.
    /// </summary>
    public IEnumerable<PowerEffect> Plating(string plating, Func<CreatureId, int> drop)
    {
        yield return new PowerEffect(
            TurnPoint.Start,
            plating,
            (owner, amount) => [new ChangePower(owner.Id, plating, -Math.Min(amount, drop(owner.Id)))]
        );
        yield return new PowerEffect(
            TurnPoint.EndEarly,
            plating,
            (owner, amount) => [effects.Block(owner.Id, amount, plating)]
        );
    }

    /// <summary>
    ///     On its last turn, Asleep takes its owner's Plating away before the Plating gives block.
    /// </summary>
    public static PowerEffect Asleep(string asleep, string plating)
    {
        return new PowerEffect(
            TurnPoint.EndVeryEarly,
            asleep,
            (owner, amount) => amount <= 1 ? [Remove(owner, plating)] : []
        );
    }

    /// <summary>
    ///     Regen heals its amount as its owner's turn ends, then drops by one.
    /// </summary>
    public PowerEffect Regen(string regen)
    {
        return new PowerEffect(
            TurnPoint.EndEarly,
            regen,
            (owner, amount) =>
            [
                effects.While(owner.Id, _ => [new Heal(owner.Id, amount, regen)]),
                new ChangePower(owner.Id, regen, -1),
            ]
        );
    }

    /// <summary>
    ///     Hailstorm hits every enemy as its owner's turn ends, while <paramref name="ready"/> says the
    ///     owner holds enough Frost.
    /// </summary>
    public PowerEffect Hailstorm(string hailstorm, Func<CreatureState, bool> ready)
    {
        return new PowerEffect(
            TurnPoint.End,
            hailstorm,
            (owner, amount) => ready(owner) ? [effects.HitAll(owner.Id, amount, hailstorm)] : []
        );
    }

    /// <summary>
    ///     Damage equal to the power's amount, which the owner takes after their turn ends, such as
    ///     Constrict. Nobody deals it when <paramref name="isDealt"/> is <see langword="false"/>.
    /// </summary>
    public PowerEffect HurtsAfterTurn(
        string power,
        TurnPoint point,
        DamageFlags flags = DamageFlags.Unpowered,
        bool isDealt = true
    )
    {
        return new PowerEffect(
            point,
            power,
            (owner, amount) => [effects.HitSelf(owner.Id, amount, power, flags, isDealt)]
        );
    }

    /// <summary>
    ///     Doom kills every creature on its side whose HP is at or below its own Doom, as the enemies'
    ///     turn ends, and after the players' has. It triggers once, for the first of them, and a summon
    ///     can't trigger it. <paramref name="answer"/> returns what each kill sets off.
    /// </summary>
    public IEnumerable<PowerEffect> Doom(string doom, Func<CreatureId, IEnumerable<ForecastEffect>> answer)
    {
        yield return new PowerEffect(TurnPoint.End, doom, (owner, _) => On(Side.Enemy, owner));
        yield return new PowerEffect(TurnPoint.AfterEnd, doom, (owner, _) => On(Side.Player, owner));

        IReadOnlyList<ForecastEffect> On(Side side, CreatureState owner)
        {
            return owner.Side == side && owner.OwnerId is null
                ? [effects.While(owner.Id, ledger => Kills(owner.Id, Doomed(side, ledger), ledger))]
                : [];
        }

        List<CreatureId> Doomed(Side side, Ledger ledger)
        {
            return ledger
                .Alive(side)
                .Where(c => LethalCountdown.DoomKills(c.Hp, c.PowerAmount(doom)))
                .Select(c => c.Id)
                .ToList();
        }

        IReadOnlyList<ForecastEffect> Kills(CreatureId owner, List<CreatureId> doomed, Ledger ledger)
        {
            if (!doomed.Contains(owner))
                return ledger[owner].IsAlive ? [new Spare(owner, doom, ledger[owner].PowerAmount(doom))] : [];

            return doomed[0] == owner
                ?
                [
                    .. doomed.Select(d => new Kill(d, doom, Above: ledger[d].PowerAmount(doom))),
                    .. doomed.SelectMany(answer),
                ]
                : [];
        }
    }

    /// <summary>
    ///     Poison hits its owner for its amount through block as their turn starts, and then drops by one.
    ///     <paramref name="accelerant"/> on the owner's opponents adds hits.
    /// </summary>
    public static PowerEffect Poison(string poison, string accelerant)
    {
        return new PowerEffect(TurnPoint.Start, poison, (owner, _) => [new Deferred(now => Ticks(owner, now))]);

        IReadOnlyList<ForecastEffect> Ticks(CreatureState owner, Ledger now)
        {
            Side opponents = owner.Side == Side.Enemy ? Side.Player : Side.Enemy;
            int ticks = Math.Min(
                now[owner.Id].PowerAmount(poison),
                1 + now.Alive(opponents).Sum(o => o.PowerAmount(accelerant))
            );
            return Enumerable.Repeat(new Deferred(l => Tick(l[owner.Id])), ticks).ToList();
        }

        IReadOnlyList<ForecastEffect> Tick(CreatureState owner)
        {
            int amount = owner.PowerAmount(poison);
            return owner.IsAlive && amount > 0
                ?
                [
                    new Hit(
                        new DamageRequest(
                            owner.Id,
                            amount,
                            Flags: DamageFlags.Unblockable | DamageFlags.Unpowered,
                            Source: poison
                        )
                    ),
                    new ChangePower(owner.Id, poison, -1),
                ]
                : [];
        }
    }

    /// <summary>
    ///     A power that its owner loses after their turn ends, such as Shadowmeld.
    /// </summary>
    public static PowerEffect EndsWithTurn(string power)
    {
        return new PowerEffect(TurnPoint.AfterEnd, power, (owner, _) => [Remove(owner, power)]);
    }

    /// <summary>
    ///     A power that gives or takes its amount of <paramref name="other"/> until its owner's turn ends,
    ///     such as Hotfix.
    /// </summary>
    public static PowerEffect LendsUntilTurnEnds(string power, string other, bool adds)
    {
        return new PowerEffect(
            TurnPoint.AfterEnd,
            power,
            (owner, amount) =>
            [
                Remove(owner, power),
                new ChangePower(owner.Id, other, adds ? -amount : amount) { Applier = owner.Id },
            ]
        );
    }

    /// <summary>
    ///     A power that gives its amount in block once, after its owner's block clears.
    /// </summary>
    public PowerEffect BlockNextTurn(string power)
    {
        return new PowerEffect(
            TurnPoint.BlockCleared,
            power,
            (owner, amount) => [effects.Block(owner.Id, amount, power), Remove(owner, power)]
        );
    }

    /// <summary>
    ///     Coolant gives its amount in block for each kind of orb its owner holds.
    /// </summary>
    public PowerEffect Coolant(string coolant, Func<CreatureState, int> orbKinds)
    {
        return new PowerEffect(
            TurnPoint.Start,
            coolant,
            (owner, amount) => [effects.Block(owner.Id, amount * orbKinds(owner), coolant)]
        );
    }

    /// <summary>
    ///     Crimson Mantle costs its owner <paramref name="selfDamage"/> HP as they draw their hand, then
    ///     gives its amount in block.
    /// </summary>
    public PowerEffect CrimsonMantle(string mantle, Func<CreatureId, decimal> selfDamage)
    {
        return new PowerEffect(
            TurnPoint.SetUp,
            mantle,
            (owner, amount) =>
            [
                effects.HitSelf(
                    owner.Id,
                    selfDamage(owner.Id),
                    mantle,
                    DamageFlags.Unblockable | DamageFlags.Unpowered
                ),
                effects.Block(owner.Id, amount, mantle),
            ]
        );
    }

    /// <summary>
    ///     Inferno costs its owner <paramref name="selfDamage"/> HP as they draw their hand.
    ///     <see cref="InfernoReader"/> forecasts what that sets off.
    /// </summary>
    public PowerEffect Inferno(string inferno, Func<CreatureId, decimal> selfDamage)
    {
        return new PowerEffect(
            TurnPoint.SetUp,
            inferno,
            (owner, _) =>
            [
                effects.HitSelf(
                    owner.Id,
                    selfDamage(owner.Id),
                    inferno,
                    DamageFlags.Unblockable | DamageFlags.Unpowered
                ),
            ]
        );
    }

    /// <summary>
    ///     A power that hits every enemy for its amount as its owner draws their hand, then goes.
    /// </summary>
    public PowerEffect HitsAllNextTurn(string power)
    {
        return new PowerEffect(
            TurnPoint.SetUp,
            power,
            (owner, amount) => [effects.HitAll(owner.Id, amount, power), Remove(owner, power)]
        );
    }

    /// <summary>
    ///     A power that gives its owner stars as their energy comes back, <paramref name="once"/> or every
    ///     turn. The stars change no HP, but <paramref name="blackHole"/> hits every enemy for them.
    /// </summary>
    public PowerEffect GivesStars(string power, string blackHole, bool once)
    {
        return new PowerEffect(
            TurnPoint.EnergyReset,
            power,
            (owner, _) =>
            [
                .. effects.HitsForStars(owner, blackHole),
                .. once ? [Remove(owner, power)] : Array.Empty<ForecastEffect>(),
            ]
        );
    }

    /// <summary>
    ///     A power that loses a stack after the enemies' turn ends, such as Weak, unless
    ///     <paramref name="skips"/> says that its owner's skips this turn.
    /// </summary>
    public static PowerEffect WearsOff(string power, Func<CreatureState, bool> skips)
    {
        return new PowerEffect(
            TurnPoint.AfterEnemiesEnd,
            power,
            (owner, _) => skips(owner)
                ? []
                :
                [
                    // Another power can have taken it away by then.
                    new Deferred(now => now[owner.Id].PowerAmount(power) > 0
                        ? [new ChangePower(owner.Id, power, -1)]
                        : []
                    ),
                ]
        );
    }

    /// <summary>
    ///     Nemesis gives its owner an <paramref name="intangible"/> after their turn ends, or removes all
    ///     they have when <paramref name="gave"/> says that it gave one a turn ago.
    /// </summary>
    public static PowerEffect Nemesis(string nemesis, string intangible, Func<CreatureId, bool> gave)
    {
        return new PowerEffect(
            TurnPoint.AfterEnd,
            nemesis,
            (owner, _) => gave(owner.Id)
                ? [new Deferred(now => [Remove(now[owner.Id], intangible)])]
                : [new ChangePower(owner.Id, intangible, 1) { Applier = owner.Id }]
        );
    }

    private static ChangePower Remove(CreatureState owner, string power)
    {
        return new ChangePower(owner.Id, power, -owner.PowerAmount(power)) { Removes = true };
    }
}
