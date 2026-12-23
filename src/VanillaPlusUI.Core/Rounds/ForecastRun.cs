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
    /// <summary>
    ///     How many branches a run reads, copies, or summarises between two looks at the time.
    /// </summary>
    public const int PACE = 32;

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

    private bool truncated;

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
    ///     finished. It always makes progress, and looks at the time after each effect on a branch, and
    ///     after at most <see cref="PACE"/> branches it only reads, copies, or summarises. Drop the run if
    ///     this throws.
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

        foreach (RoundStep step in steps)
        {
            // The game visits creatures in combat order, and each reader reads the state the ones before it left.
            foreach (CreatureId actor in start.Creatures.Select(c => c.Id))
            {
                if (step == RoundStep.EnemyActions)
                {
                    work.Push(MarkDead(branches, actor));
                    yield return null;
                }

                foreach (IEffectReader reader in readers)
                {
                    // Stays null while the reader leaves every branch alone, which spares the merge.
                    BranchSet? next = null;

                    for (int i = 0; i < branches.Count; i++)
                    {
                        if (PauseAt(i))
                            yield return null;

                        IReadOnlyList<ForecastEffect> effects = Listed(reader.Read(step, actor, branches[i].Ledger));

                        if (effects.Count == 0)
                        {
                            next?.Add(branches[i]);
                            continue;
                        }

                        if (next is null)
                        {
                            next = new BranchSet();
                            work.Push(Copy(branches, i, next));
                            yield return null;
                        }

                        work.Push(ApplyAll(branches[i], effects, step, 1, next));
                        yield return null;

                        // Later branches can still merge into these, so the set gets some room past the limit.
                        if (next.Branches.Count / 2 > maxBranches)
                        {
                            work.Push(KeepLikeliest(next));
                            yield return null;
                        }
                    }

                    if (next is not null && next.Branches.Count > maxBranches)
                    {
                        work.Push(KeepLikeliest(next));
                        yield return null;
                    }

                    branches = next?.Branches ?? branches;
                    yield return null;
                }
            }
        }

        Dictionary<CreatureId, CreatureForecast> creatures = new();

        foreach (CreatureId id in start.Creatures.Select(c => c.Id))
        {
            work.Push(Summarise(id, branches, creatures));
            yield return null;
        }

        Result = new ForecastResult(start, branches, truncated, creatures);
    }

    /// <summary>
    ///     Whether a loop over branches pauses before the item at <paramref name="index"/>.
    /// </summary>
    private static bool PauseAt(int index)
    {
        return index % PACE == PACE - 1;
    }

    private static IEnumerator Copy(List<Branch> branches, int count, BranchSet output)
    {
        for (int i = 0; i < count; i++)
        {
            if (PauseAt(i))
                yield return null;

            output.Add(branches[i]);
        }
    }

    /// <summary>
    ///     Drops the least likely branches from <paramref name="set"/> to bring it down to the branch
    ///     limit, and keeps the rest in their order.
    /// </summary>
    private IEnumerator KeepLikeliest(BranchSet set)
    {
        truncated = true;
        List<Branch> branches = set.Branches;
        PriorityQueue<int, (double Probability, int Earliness)> likeliest = new(maxBranches + 1);

        for (int i = 0; i < branches.Count; i++)
        {
            if (PauseAt(i))
                yield return null;

            likeliest.Enqueue(i, (branches[i].Probability, -i));
            if (likeliest.Count > maxBranches)
                likeliest.Dequeue();
        }

        List<Branch> kept = likeliest.UnorderedItems.Select(e => e.Element).Order().Select(i => branches[i]).ToList();
        set.Clear();
        work.Push(Copy(kept, kept.Count, set));
        yield return null;
    }

    /// <summary>
    ///     Records in each branch where <paramref name="actor"/> is dead that it died before it could act.
    /// </summary>
    private static IEnumerator MarkDead(List<Branch> branches, CreatureId actor)
    {
        for (int i = 0; i < branches.Count; i++)
        {
            if (PauseAt(i))
                yield return null;

            CreatureState state = branches[i].Ledger[actor];
            if (state.IsAlive)
                continue;

            state = state.WithHistories(h => h with { DiedBeforeActing = true });
            branches[i] = branches[i] with { Ledger = branches[i].Ledger.With(state) };
        }
    }

    /// <summary>
    ///     Adds one creature's summary over every outcome to <paramref name="summaries"/>.
    /// </summary>
    private static IEnumerator Summarise(
        CreatureId id,
        List<Branch> outcomes,
        Dictionary<CreatureId, CreatureForecast> summaries
    )
    {
        CreatureTally tally = new(id);

        for (int i = 0; i < outcomes.Count; i++)
        {
            if (PauseAt(i))
                yield return null;

            tally.Add(outcomes[i]);
        }

        summaries[id] = tally.Summary();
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

        if (effects.Count == 0)
            output.Add(branch);

        IReadOnlyList<Branch> branches = [branch];

        for (int i = 0; i < effects.Count; i++)
        {
            bool last = i == effects.Count - 1;
            BranchSet next = last ? output : new BranchSet();

            foreach (Branch current in branches)
            {
                Apply(current, effects[i], step, depth, next);
                yield return null;
            }

            if (!last && next.Branches.Count > maxBranches)
            {
                work.Push(KeepLikeliest(next));
                yield return null;
            }

            branches = next.Branches;
        }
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
                    if (step < RoundStep.EnemyActions)
                        target = target.WithHistories(h => h with { BlockArriving = h.BlockArriving + gain.Amount });

                    ledger = ledger.With(target with { Block = target.Block + gain.Amount });
                    events.Add(new BlockGained(gain.Target, gain.Amount));
                }

                break;

            case ClearBlock clear:
                if (ledger[clear.Target].Block > 0)
                {
                    CreatureState target = ledger[clear.Target];
                    events.Add(new BlockLost(clear.Target, target.Block));
                    if (step < RoundStep.EnemyActions)
                        target = target.WithHistories(h => h with { BlockArriving = 0 });

                    ledger = ledger.With(target with { Block = 0 });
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
        List<ForecastEffect>? reactions = null;

        foreach (LedgerEvent change in events)
        {
            foreach (IReactiveReader reactor in reactors)
            {
                IReadOnlyList<ForecastEffect> listed = Listed(reactor.React(change, step, ledger));
                if (listed.Count > 0)
                    (reactions ??= new List<ForecastEffect>()).AddRange(listed);
            }
        }

        if (reactions is null)
            output.Add(applied);
        else
            work.Push(ApplyAll(applied, reactions, step, depth + 1, output));
    }
}
