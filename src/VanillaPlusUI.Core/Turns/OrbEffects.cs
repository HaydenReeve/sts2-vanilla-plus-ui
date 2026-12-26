using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     The game's rules for orbs. Each effect reads the row as it applies, so what channels, evokes, or
///     charges an orb counts for everything after it.
/// </summary>
public sealed class OrbEffects
{
    private readonly TurnEffects effects;
    private readonly string hibernate;
    private readonly IOrbStages stages;

    /// <summary>
    ///     Creates the rules. <paramref name="hibernate"/> is the adapter's identifier for the power that
    ///     shares Frost's block.
    /// </summary>
    public OrbEffects(IOrbStages stages, TurnEffects effects, string hibernate)
    {
        this.stages = stages;
        this.effects = effects;
        this.hibernate = hibernate;
    }

    /// <summary>
    ///     Returns what <paramref name="command"/> does at <paramref name="step"/>.
    /// </summary>
    public ForecastEffect Do(OrbCommand command, RoundStep step)
    {
        return effects.While(
            command.Owner,
            ledger => ledger[command.Owner].Orbs is not
                { } row
                ? []
                : command switch
                {
                    ChannelOrb channel => Channel(channel, row, step, ledger),
                    EvokeOrb evoke => row.Orbs.IsEmpty
                        ? []
                        : Evoke(evoke.Owner, evoke.Last ? row.Orbs[^1] : row.Orbs[0], evoke.Removes, step, ledger),
                    TriggerOrb trigger => row.Find(trigger.Model) is
                        { } orb
                        ? Trigger(orb, trigger, step, ledger)
                        : stages.Unread(command, step, ledger),
                    ChangeOrbSlots change => [new ChangeOrbs(command.Owner, row.WithSlots(change.Amount))],
                    _ => stages.Unread(command, step, ledger),
                }
        );
    }

    /// <summary>
    ///     Returns what the passive of <paramref name="orb"/> does once. <paramref name="spent"/> is how
    ///     much of the owner's Hibernate has gone since the ledger was written.
    /// </summary>
    public ForecastEffect Passive(CreatureId owner, Orb orb, CreatureId? target = null, int spent = 0)
    {
        return effects.While(
            owner,
            ledger =>
            {
                OrbRow row = ledger[owner].Orbs!;
                Orb now = row.Find(orb.Model) ?? orb;
                decimal amount = stages.ModifyValue(now, now.Passive, ledger);
                return amount <= 0m
                    ? []
                    : now.Kind switch
                    {
                        OrbKind.HitRandom when target is
                            { } aimed => [effects.HitOne(owner, aimed, amount, now.Source)],
                        OrbKind.HitRandom => [effects.HitRandom(owner, amount, now.Source)],
                        OrbKind.Block => Block(owner, amount, spent, now, ledger),
                        OrbKind.HitAll =>
                        [
                            new ChangeOrbs(owner, row.With(now with { Passive = decimal.Max(0m, now.Passive - 1m) })),
                            effects.HitAll(owner, amount, now.Source),
                        ],
                        OrbKind.HitWeakest =>
                        [
                            new ChangeOrbs(owner, row.With(now with { Evoke = now.Evoke + amount })),
                        ],
                        _ => [],
                    };
            }
        );
    }

    /// <summary>
    ///     Returns what the passive of <paramref name="orb"/> does as many times as it triggers at once.
    /// </summary>
    public ForecastEffect Passives(CreatureId owner, Orb orb, RoundStep step)
    {
        return effects.While(
            owner,
            ledger => stages.TriggersOf(orb, step, ledger) is
                { } times
                ? Enumerable.Repeat(Passive(owner, orb), times).ToList()
                : [.. stages.Unread(orb, step, ledger), Passive(owner, orb)]
        );
    }

    private IReadOnlyList<ForecastEffect> Trigger(Orb orb, TriggerOrb trigger, RoundStep step, Ledger ledger)
    {
        return orb.Kind == OrbKind.Unknown ? stages.Unread(orb, step, ledger) :
            trigger.CanRepeat ? [Passives(trigger.Owner, orb, step)] : [Passive(trigger.Owner, orb, trigger.Target)];
    }

    private IReadOnlyList<ForecastEffect> Channel(ChannelOrb channel, OrbRow row, RoundStep step, Ledger ledger)
    {
        CreatureId owner = channel.Owner;
        if (row.Slots == 0)
            return row.OpensSlot ? [new ChangeOrbs(owner, row.WithSlots(1)), Do(channel, step)] : [];

        return
        [
            .. row.Orbs.Length < row.Slots ? [] : Evoke(owner, row.Orbs[0], true, step, ledger),
            effects.While(owner, now => Join(channel, now[owner].Orbs!, step)),
        ];
    }

    private IReadOnlyList<ForecastEffect> Join(ChannelOrb channel, OrbRow row, RoundStep step)
    {
        return stages.Make(channel.Owner, channel.Kind, row) is not
            { } orb
            ? [new Deferred(now => stages.Unread(channel.Kind, step, now))]
            :
            [
                new ChangeOrbs(channel.Owner, row with { Orbs = row.Orbs.Add(orb) }),
                effects.While(
                    channel.Owner,
                    now => stages.AfterChannelled(channel.Owner, orb, step, now).ToList()
                ),
            ];
    }

    /// <summary>
    ///     Returns what evoking <paramref name="orb"/> does. It leaves the row before it acts.
    /// </summary>
    private IReadOnlyList<ForecastEffect> Evoke(CreatureId owner, Orb orb, bool removes, RoundStep step, Ledger ledger)
    {
        IReadOnlyList<ForecastEffect> acts = orb.Kind switch
        {
            OrbKind.HitRandom => [effects.HitRandom(owner, Value(orb.Evoke), orb.Source, t => [Answers(t)])],
            OrbKind.Block =>
            [
                .. Block(owner, Value(orb.Evoke), 0, orb, ledger), Answers(Sharers(owner, 0, ledger).ToList()),
            ],
            OrbKind.HitAll when Value(orb.Passive) * 2m is var amount and > 0m =>
            [
                effects.HitAll(owner, amount, orb.Source), Answers(effects.Opponents(owner, ledger)),
            ],
            OrbKind.HitAll => [Answers([])],
            OrbKind.HitWeakest when effects.Opponents(owner, ledger) is [_, ..] enemies
                && enemies.MinBy(e => ledger[e].Hp) is var weakest =>
                [
                    effects.HitOne(owner, weakest, orb.Evoke, orb.Source), Answers([weakest]),
                ],
            OrbKind.HitWeakest => [Answers([])],
            OrbKind.None => [Answers([owner])],
            _ => stages.Unread(orb, step, ledger),
        };
        return removes ? [new ChangeOrbs(owner, ledger[owner].Orbs!.Without(orb)), .. acts] : acts;

        decimal Value(decimal amount)
        {
            return stages.ModifyValue(orb, amount, ledger);
        }

        ForecastEffect Answers(IReadOnlyList<CreatureId> targets)
        {
            return effects.While(owner, now => stages.AfterEvoked(orb, targets, step, now).ToList());
        }
    }

    private IReadOnlyList<ForecastEffect> Block(CreatureId owner, decimal amount, int spent, Orb orb, Ledger ledger)
    {
        return Sharers(owner, spent, ledger).Select(p => effects.Block(p, amount, orb.Source)).ToList();
    }

    private IEnumerable<CreatureId> Sharers(CreatureId owner, int spent, Ledger ledger)
    {
        return ledger[owner].PowerAmount(hibernate) > spent
            ? ledger.Creatures.Where(c => c.Orbs is not null).Select(c => c.Id).OrderByDescending(p => p == owner)
            : [owner];
    }
}
