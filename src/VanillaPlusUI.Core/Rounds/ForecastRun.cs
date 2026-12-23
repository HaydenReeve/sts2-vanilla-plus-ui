using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     One forecast in progress. A caller advances it within a time budget, resumes it on a later
///     frame, and drops it when the game state changes, because readers read the live game as the run
///     goes.
/// </summary>
public sealed class ForecastRun
{
    private readonly List<LedgerEvent> events = new();
    private readonly int maxBranches;
    private readonly IReactiveReader[] reactors;
    private readonly IEffectReader[] readers;
    private readonly DamageResolver resolver;

    /// <summary>
    ///     The work in progress, innermost last. Each item pauses after every step, and an item that
    ///     pushes another resumes once that one has finished.
    /// </summary>
    private readonly Stack<IEnumerator> work = new();

    /// <summary>
    ///     The finished forecast, or <see langword="null"/> while the run has work left.
    /// </summary>
    public ForecastResult? Result { get; private set; }

    internal ForecastRun(
        DamageResolver resolver,
        IEffectReader[] readers,
        IReactiveReader[] reactors,
        int maxBranches,
        Ledger start,
        IEnumerable<RoundStep> steps
    )
    {
        this.resolver = resolver;
        this.readers = readers;
        this.reactors = reactors;
        this.maxBranches = maxBranches;
        work.Push(Replay(start, steps));
    }

    /// <summary>
    ///     Works until the run finishes or <paramref name="budget"/> is spent, and returns whether it
    ///     finished. It applies at least one effect to one branch however small the budget, and checks the
    ///     time after each. Drop the run if this throws.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     A reader's effects nest deeper than <see cref="ForecastRunner.MAX_DEPTH"/>.
    /// </exception>
    public bool Advance(TimeSpan budget)
    {
        long began = Stopwatch.GetTimestamp();

        while (work.TryPeek(out IEnumerator? current))
        {
            if (!current.MoveNext())
                work.Pop();

            if (Stopwatch.GetElapsedTime(began) >= budget)
                break;
        }

        return work.Count == 0;
    }

    private IEnumerator Replay(Ledger start, IEnumerable<RoundStep> steps)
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

                foreach (IEffectReader reader in readers)
                {
                    // Stays null while the reader leaves every branch alone, which spares the merge.
                    BranchSet? next = null;

                    for (int i = 0; i < branches.Count; i++)
                    {
                        IReadOnlyList<ForecastEffect> effects = Listed(reader.Read(step, actor, branches[i].Ledger));

                        if (effects.Count == 0)
                        {
                            next?.Add(branches[i]);
                            continue;
                        }

                        next ??= new BranchSet(branches.Take(i));
                        work.Push(ApplyAll(branches[i], effects, step, 1, next));
                        yield return null;
                    }

                    branches = next?.Merged() ?? branches;
                    yield return null;
                }
            }

            if (branches.Count > maxBranches)
            {
                truncated = true;
                branches = branches.OrderByDescending(b => b.Probability).Take(maxBranches).ToList();
            }
        }

        Result = new ForecastResult(start, branches, truncated, deathsBeforeActing);
    }

    /// <summary>
    ///     Copies a reader's effects, so the reader does its work now. Most reads return an empty
    ///     collection, which needs no copy.
    /// </summary>
    private static IReadOnlyList<ForecastEffect> Listed(IEnumerable<ForecastEffect> effects)
    {
        return effects.TryGetNonEnumeratedCount(out int count) && count == 0
            ? Array.Empty<ForecastEffect>()
            : effects.ToList();
    }

    /// <summary>
    ///     Applies <paramref name="effects"/> in order to a branch, and adds every branch that comes of it
    ///     to <paramref name="output"/>.
    /// </summary>
    private IEnumerator ApplyAll(
        Branch branch,
        IReadOnlyList<ForecastEffect> effects,
        RoundStep step,
        int depth,
        BranchSet output
    )
    {
        if (depth > ForecastRunner.MAX_DEPTH)
        {
            throw new InvalidOperationException(
                $"Forecast effects nested deeper than {ForecastRunner.MAX_DEPTH} at {step}; a reader may be feeding itself."
            );
        }

        List<Branch> branches = [branch];

        foreach (ForecastEffect effect in effects)
        {
            BranchSet next = new([]);

            foreach (Branch current in branches)
            {
                Apply(current, effect, step, depth, next);
                yield return null;
            }

            branches = next.Merged();
        }

        foreach (Branch final in branches)
            output.Add(final);
    }

    /// <summary>
    ///     Applies one effect to a branch. The branches that come of it reach <paramref name="output"/>
    ///     now, or once the work this pushes has finished.
    /// </summary>
    private void Apply(Branch branch, ForecastEffect effect, RoundStep step, int depth, BranchSet output)
    {
        Ledger ledger = branch.Ledger;
        events.Clear();

        switch (effect)
        {
            case RandomChoice choice:
                IReadOnlyList<CreatureId> candidates = choice.Candidates(ledger);

                if (candidates.Count == 0)
                {
                    output.Add(branch);
                    return;
                }

                Branch share = branch with { Probability = branch.Probability / candidates.Count };

                // The last item pushed runs first, so the candidates go on in reverse.
                for (int i = candidates.Count - 1; i >= 0; i--)
                    work.Push(ApplyAll(share, choice.Then(candidates[i]), step, depth + 1, output));

                return;

            case Deferred deferred:
                work.Push(ApplyAll(branch, deferred.Resolve(ledger), step, depth + 1, output));
                return;

            case Hit hit:
                ledger = resolver.Resolve(ledger, hit.Request, events);
                break;

            case GainBlock gain:
                if (gain.Amount > 0 && ledger[gain.Target].IsAlive)
                {
                    CreatureState target = ledger[gain.Target];
                    int arriving = step < RoundStep.EnemyActions ? gain.Amount : 0;
                    ledger = ledger.With(
                        target with
                        {
                            Block = target.Block + gain.Amount, BlockArriving = target.BlockArriving + arriving,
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

        Branch applied = branch with { Ledger = ledger };
        List<ForecastEffect> reactions = new();

        foreach (LedgerEvent change in events)
        {
            foreach (IReactiveReader reactor in reactors)
                reactions.AddRange(reactor.React(change, step, ledger));
        }

        if (reactions.Count == 0)
            output.Add(applied);
        else
            work.Push(ApplyAll(applied, reactions, step, depth + 1, output));
    }
}
