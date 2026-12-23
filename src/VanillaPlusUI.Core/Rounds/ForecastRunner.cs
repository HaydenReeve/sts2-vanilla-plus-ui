using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     Replays one round step by step over every branch of the forecast, asking the readers what
///     happens at each step.
/// </summary>
public sealed class ForecastRunner
{
    /// <summary>
    ///     How deeply effects may nest through reactions, deferred effects, and random choices.
    /// </summary>
    public const int MAX_DEPTH = 32;

    private readonly int maxBranches;
    private readonly IReadOnlyList<IReactiveReader> reactors;
    private readonly IReadOnlyList<IEffectReader> readers;

    private readonly DamageResolver resolver;

    /// <summary>
    ///     Creates a runner over the game's damage resolution and the registered readers.
    /// </summary>
    public ForecastRunner(
        DamageResolver resolver,
        IReadOnlyList<IEffectReader> readers,
        IReadOnlyList<IReactiveReader> reactors,
        int maxBranches = 4096
    )
    {
        this.resolver = resolver;
        this.readers = readers;
        this.reactors = reactors;
        this.maxBranches = maxBranches;
    }

    /// <summary>
    ///     Runs <paramref name="steps"/> from <paramref name="start"/> and returns every outcome with its
    ///     chance.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     A reader's effects nest deeper than <see cref="MAX_DEPTH"/>.
    /// </exception>
    public ForecastResult Run(Ledger start, IEnumerable<RoundStep> steps)
    {
        List<Branch> branches = [new(start, 1d)];
        Dictionary<CreatureId, double> deathsBeforeActing = new();
        bool truncated = false;

        foreach (RoundStep step in steps)
        {
            // The game visits creatures in combat order, and each reader reads the state the ones before it left.
            foreach (CreatureId actor in start.Creatures.Select(c => c.Id))
            {
                if (step == RoundStep.EnemyActions)
                    deathsBeforeActing[actor] = branches.Where(b => !b.Ledger[actor].IsAlive).Sum(b => b.Probability);

                IEnumerable<ForecastEffect> reads
                    = readers.Select(r => new Deferred(ledger => r.Read(step, actor, ledger).ToList()));
                branches = ApplyAll(branches, reads, step, 0);
            }

            if (branches.Count > maxBranches)
            {
                truncated = true;
                branches = branches.OrderByDescending(b => b.Probability).Take(maxBranches).ToList();
            }
        }

        return new ForecastResult(start, branches, truncated, deathsBeforeActing);
    }

    private List<Branch> ApplyAll(List<Branch> branches, IEnumerable<ForecastEffect> effects, RoundStep step, int depth)
    {
        if (depth > MAX_DEPTH)
        {
            throw new InvalidOperationException(
                $"Forecast effects nested deeper than {MAX_DEPTH} at {step}; a reader may be feeding itself."
            );
        }

        foreach (ForecastEffect effect in effects)
            branches = Merge(branches.SelectMany(b => Apply(b, effect, step, depth)));

        return branches;
    }

    private List<Branch> Apply(Branch branch, ForecastEffect effect, RoundStep step, int depth)
    {
        Ledger ledger = branch.Ledger;

        switch (effect)
        {
            case RandomChoice choice:
                IReadOnlyList<CreatureId> candidates = choice.Candidates(ledger);
                if (candidates.Count == 0)
                    return [branch];

                Branch share = branch with { Probability = branch.Probability / candidates.Count };
                return candidates.SelectMany(c => ApplyAll([share], choice.Then(c), step, depth + 1)).ToList();

            case Deferred deferred:
                return ApplyAll([branch], deferred.Resolve(ledger), step, depth + 1);
        }

        List<LedgerEvent> events = new();

        switch (effect)
        {
            case Hit hit:
                (ledger, IReadOnlyList<LedgerEvent> hitEvents) = resolver.Resolve(ledger, hit.Request);
                events.AddRange(hitEvents);
                break;

            case GainBlock gain:
                if (gain.Amount > 0 && ledger[gain.Target].IsAlive)
                {
                    CreatureState target = ledger[gain.Target];
                    ledger = ledger.With(
                        target with
                        {
                            Block = target.Block + gain.Amount,
                            BlockArriving
                            = target.BlockArriving + (step < RoundStep.EnemyActions ? gain.Amount : 0),
                        }
                    );
                    events.Add(new BlockGained(gain.Target, gain.Amount));
                }

                break;

            case ClearBlock clear:
                if (ledger[clear.Target].Block > 0)
                {
                    events.Add(new BlockLost(clear.Target, ledger[clear.Target].Block));
                    ledger = ledger.With(ledger[clear.Target] with { Block = 0 });
                }

                break;

            case ChangePower change:
                if (change.Delta != 0 && ledger[change.Target].IsAlive)
                {
                    ledger = ledger.With(ledger[change.Target].WithPowerDelta(change.PowerId, change.Delta));
                    events.Add(new PowerChanged(change.Target, change.PowerId, change.Delta));
                }

                break;

            case Kill kill:
                if (ledger[kill.Target].IsAlive)
                {
                    (ledger, _) = DamageResolver.LoseHp(
                        ledger,
                        kill.Target,
                        ledger[kill.Target].Hp,
                        null,
                        kill.Source,
                        events
                    );
                }

                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(effect),
                    effect,
                    "The runner has no rule for this effect."
                );
        }

        List<Branch> applied = [branch with { Ledger = ledger }];
        List<ForecastEffect> reactions = events
            .SelectMany(change => reactors.SelectMany(r => r.React(change, step, ledger)))
            .ToList();
        return reactions.Count == 0 ? applied : ApplyAll(applied, reactions, step, depth + 1);
    }

    private static List<Branch> Merge(IEnumerable<Branch> branches)
    {
        BranchSet merged = new();
        foreach (Branch branch in branches)
            merged.Add(branch);

        return merged.Merged();
    }
}
