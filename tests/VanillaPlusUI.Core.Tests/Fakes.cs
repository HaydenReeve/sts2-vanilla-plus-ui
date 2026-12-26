using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     Plain damage stages: Weak on the dealer cuts damage by a quarter, Slippery caps HP loss at one,
///     Buffer cancels a hit's HP loss, Cap limits the HP a creature loses in a turn, a summon with
///     "Wall" takes its owner's hits ahead of block, and a summon with "Guard" takes its owner's
///     unblocked damage.
/// </summary>
internal sealed class FakeStages : IDamageStages
{
    public const string WEAK = "Weak";
    public const string SLIPPERY = "Slippery";
    public const string GUARD = "Guard";
    public const string WALL = "Wall";
    public const string BUFFER = "Buffer";
    public const string CAP = "Cap";
    public const string LOST_THIS_TURN = "Lost this turn";

    public decimal ModifyDamage(DamageRequest request, Ledger ledger)
    {
        bool weak = request.Dealer is
                { } dealer
            && ledger[dealer].PowerAmount(WEAK) > 0;
        return weak ? Math.Floor(request.Amount * 0.75m) : request.Amount;
    }

    public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger)
    {
        return ledger.Creatures.FirstOrDefault(c => c.OwnerId == request.Target && c.IsAlive && c.PowerAmount(WALL) > 0)
            ?.Id;
    }

    public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
    {
        CreatureState? guard
            = ledger.Creatures.FirstOrDefault(c => c.OwnerId == request.Target && c.IsAlive && c.PowerAmount(GUARD) > 0
            );
        return amount > 0m && guard is not null ? guard.Id : request.Target;
    }

    public decimal ModifyHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        HpLossPhase phase,
        Ledger ledger,
        out IReadOnlyList<PowerRef> modifiers
    )
    {
        modifiers = [];
        if (phase != HpLossPhase.AfterUnblockedRedirect || amount <= 0m)
            return amount;

        if (ledger[receiver].PowerAmount(BUFFER) > 0)
        {
            modifiers = [new PowerRef(receiver, BUFFER)];
            return 0m;
        }

        if (ledger[receiver].PowerAmount(CAP) > 0)
            amount = Math.Min(amount, ledger[receiver].PowerAmount(CAP) - ledger[receiver].PowerAmount(LOST_THIS_TURN));

        return ledger[receiver].PowerAmount(SLIPPERY) > 0 ? Math.Min(amount, 1m) : amount;
    }
}

/// <summary>
///     A reader that returns effects for one creature at one step.
/// </summary>
internal sealed class StepReader : IEffectReader
{
    private readonly CreatureId actor;
    private readonly Func<Ledger, IEnumerable<ForecastEffect>> effects;
    private readonly RoundStep step;

    public StepReader(RoundStep step, CreatureId actor, Func<Ledger, IEnumerable<ForecastEffect>> effects)
    {
        this.step = step;
        this.actor = actor;
        this.effects = effects;
    }

    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        return step == this.step && actor == this.actor ? effects(ledger) : Enumerable.Empty<ForecastEffect>();
    }
}

/// <summary>A reactive reader built from a function.</summary>
internal sealed class LambdaReactor : IReactiveReader
{
    private readonly Func<LedgerEvent, Ledger, IEnumerable<ForecastEffect>> react;

    public LambdaReactor(Func<LedgerEvent, Ledger, IEnumerable<ForecastEffect>> react)
    {
        this.react = react;
    }

    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        return react(change, ledger);
    }
}

/// <summary>
///     The round the tests and the benchmarks share: an enemy's attack, Poison, Lightning, and a run
///     over the fakes.
/// </summary>
internal static class FakeRound
{
    public const string POISON = "Poison";
    public const string LIGHTNING = "Lightning";

    public static IReadOnlyList<RoundStep> Steps { get; } = Enum.GetValues<RoundStep>();

    /// <summary>
    ///     Takes one Slippery off a creature each time it loses HP.
    /// </summary>
    public static LambdaReactor SlipperyWearsOff { get; } = new((change, ledger) =>
        change is HpLost lost && ledger[lost.Creature].PowerAmount(FakeStages.SLIPPERY) > 0
            ? [new ChangePower(lost.Creature, FakeStages.SLIPPERY, -1)]
            : []
    );

    /// <summary>
    ///     An enemy attack that hits every player, dead or alive, read from the enemy's state at each hit.
    /// </summary>
    public static StepReader Attack(CreatureId enemy, int damage, int hits = 1)
    {
        Deferred hit = new(ledger => ledger[enemy].IsAlive
            ? ledger
                .Creatures.Where(p => p.Side == Side.Player && p.OwnerId is null)
                .Select(p => new Hit(new DamageRequest(p.Id, damage, enemy, Source: HpLoss.ATTACK)))
                .ToList()
            : []
        );
        return new StepReader(RoundStep.EnemyActions, enemy, _ => Enumerable.Repeat(hit, hits));
    }

    public static StepReader Poison(CreatureId target, int amount)
    {
        return new StepReader(
            RoundStep.EnemyTurnStart,
            target,
            _ =>
            [
                new Hit(
                    new DamageRequest(
                        target,
                        amount,
                        Flags: DamageFlags.Unblockable | DamageFlags.Unpowered,
                        Source: POISON
                    )
                ),
            ]
        );
    }

    public static RandomChoice Lightning(int damage, string source = LIGHTNING)
    {
        return new RandomChoice(
            ledger => ledger.Alive(Side.Enemy).Select(e => e.Id).ToList(),
            target => [new Hit(new DamageRequest(target, damage, Flags: DamageFlags.Unpowered, Source: source))]
        );
    }

    /// <summary>
    ///     The chance a creature ends the round on <paramref name="hp"/>.
    /// </summary>
    public static double ChanceOf(this CreatureForecast forecast, int hp)
    {
        return forecast.Outcomes.Where(o => o.Hp == hp).Sum(o => o.Chance);
    }

    public static ForecastResult Run(
        Ledger start,
        IEnumerable<IEffectReader> readers,
        IEnumerable<IReactiveReader>? reactors = null,
        int maxBranches = ForecastRunner.MAX_BRANCHES
    )
    {
        return Runner(readers, reactors, maxBranches).Run(start, Steps);
    }

    public static ForecastRunner Runner(
        IEnumerable<IEffectReader> readers,
        IEnumerable<IReactiveReader>? reactors = null,
        int maxBranches = ForecastRunner.MAX_BRANCHES
    )
    {
        return new ForecastRunner(
            new DamageResolver(new FakeStages()),
            readers.ToList(),
            (reactors ?? []).ToList(),
            maxBranches
        );
    }
}
