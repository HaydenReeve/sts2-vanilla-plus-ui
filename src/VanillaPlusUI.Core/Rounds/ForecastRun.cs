using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     One forecast in progress. A caller advances it within a time budget, resumes it on a later
///     frame, and drops it when the game state changes, because readers read the live game as the run
///     goes.
/// </summary>
public sealed class ForecastRun
{
    /// <summary>
    ///     How many branches a run reads, copies, trims, or summarises between two looks at the time.
    /// </summary>
    public const int PACE = 32;

    /// <summary>
    ///     What stands for an effect that threw, where the display names what a forecast leaves out.
    /// </summary>
    public const string FAULT = "fault";

    private readonly List<LedgerEvent> events = new();

    /// <summary>
    ///     What each creature's forecast leaves out: what was known from the start, and what the round has
    ///     met since.
    /// </summary>
    private readonly Dictionary<CreatureId, IReadOnlyList<string>> leftOut;

    private readonly int maxBranches;
    private readonly Action<Exception>? onFault;

    /// <summary>
    ///     The players alive at the start. One who dies in the round goes on needing more HP for all that
    ///     would still have come.
    /// </summary>
    private readonly HashSet<CreatureId> players;

    private readonly IReactiveReader[] reactors;
    private readonly IEffectReader[] readers;
    private readonly ReceiptRecorder? recorder;
    private readonly DamageResolver resolver;

    private readonly Func<RoundStep, CreatureId, bool>? takesPart;

    /// <summary>
    ///     The work in progress, innermost last. Each item pauses after every step, and an item that
    ///     pushes another resumes once that one has finished.
    /// </summary>
    private readonly Stack<IEnumerator> work = new();

    /// <inheritdoc cref="ForecastRunner.TakesOver"/>
    internal Func<Hit, RoundStep, bool, Ledger, IReadOnlyList<ForecastEffect>?>? TakesOver { get; init; }

    private int steps;
    private bool truncated;

    /// <summary>
    ///     The finished forecast, or <see langword="null"/> while the run has work left or once it has
    ///     stopped at <see cref="ForecastRunner.MAX_STEPS"/>, <see cref="ForecastRunner.MAX_EFFECTS"/>,
    ///     <see cref="ForecastRunner.MAX_DEPTH"/>, or something <see cref="NotPreviewed"/>.
    /// </summary>
    public ForecastResult? Result { get; private set; }

    /// <summary>
    ///     What the run couldn't work out, or <see langword="null"/>. See
    ///     <see cref="Rounds.NotPreviewed"/>.
    /// </summary>
    public string? NotPreviewed { get; private set; }

    /// <summary>
    ///     The random hits of the card that the run plays, or <see langword="null"/> when it has none. The
    ///     run keeps them for the display, and its <see cref="Result"/> counts them already.
    /// </summary>
    public RandomHits? RandomHits { get; set; }

    /// <summary>
    ///     Whether the run has ended, with a <see cref="Result"/> or without one.
    /// </summary>
    public bool IsDone => work.Count == 0;

    /// <summary>
    ///     Why the run ended without a <see cref="Result"/>, or <see langword="null"/> when it has one or
    ///     still has work left.
    /// </summary>
    public Refusal? Refused => !IsDone || Result is not null ? null :
        NotPreviewed is null ? Refusal.TooMuchWork : Refusal.Unreadable;

    internal ForecastRun(
        DamageResolver resolver,
        IEffectReader[] readers,
        IReactiveReader[] reactors,
        int maxBranches,
        Ledger start,
        IEnumerable<RoundStep> steps,
        IReadOnlyDictionary<CreatureId, IReadOnlyList<string>>? notPreviewed,
        bool canWin,
        Func<RoundStep, CreatureId, bool>? takesPart,
        ReceiptRecorder? recorder,
        Action<Exception>? onFault
    )
    {
        this.onFault = onFault;
        this.takesPart = takesPart;
        this.recorder = recorder;
        this.resolver = resolver;
        this.readers = readers;
        this.reactors = reactors;
        this.maxBranches = maxBranches;
        players = start.Alive(Side.Player).Where(p => p.OwnerId is null).Select(p => p.Id).ToHashSet();
        leftOut = new Dictionary<CreatureId, IReadOnlyList<string>>(
            notPreviewed ?? new Dictionary<CreatureId, IReadOnlyList<string>>()
        );
        work.Push(Replay(start, steps, canWin && start.HasAlive(Side.Enemy)));
    }

    /// <summary>
    ///     Creates a run that has ended before it began. What it leaves out is never read.
    /// </summary>
    private ForecastRun(string source)
    {
        NotPreviewed = source;
        leftOut = [];
        players = [];
        readers = [];
        reactors = [];
        resolver = null!;
    }

    /// <summary>
    ///     Returns a run without a <see cref="Result"/>, because nobody can say what
    ///     <paramref name="source"/> does.
    /// </summary>
    public static ForecastRun Refuse(string source)
    {
        return new ForecastRun(source);
    }

    /// <summary>
    ///     Returns a finished run in which <paramref name="source"/> leaves everyone in
    ///     <paramref name="start"/> in doubt, for a round that nobody can say anything about.
    /// </summary>
    public static ForecastRun Doubt(Ledger start, string source)
    {
        Dictionary<CreatureId, IReadOnlyList<string>> everyone = start.Creatures.ToDictionary(
            c => c.Id,
            _ => (IReadOnlyList<string>)[source]
        );
        ForecastRun run = new(null!, [], [], 1, start, [], everyone, true, null, null, null);
        run.Advance(TimeSpan.MaxValue);
        return run;
    }

    /// <summary>
    ///     Works until the run ends or <paramref name="budget"/> is spent, and returns whether it ended.
    ///     It always makes progress, and looks at the time after each effect on a branch, and after at
    ///     most <see cref="PACE"/> branches it only reads, copies, trims, or summarises. Marking the dead
    ///     and picking the likeliest branches are cheap enough to run whole. Drop the run if this throws.
    /// </summary>
    public bool Advance(TimeSpan budget)
    {
        long began = Stopwatch.GetTimestamp();

        while (work.TryPeek(out IEnumerator? current))
        {
            if (++steps > ForecastRunner.MAX_STEPS)
            {
                work.Clear();
                break;
            }

            if (!current.MoveNext())
                work.Pop();

            if (Stopwatch.GetElapsedTime(began) >= budget)
                break;
        }

        return IsDone;
    }

    private IEnumerator Replay(Ledger start, IEnumerable<RoundStep> steps, bool canWin)
    {
        // An earlier forecast's outcome can start this one, and its past isn't part of this round.
        Ledger fresh = new(start.Creatures.Select(c => c.WithoutPast()));
        List<Branch> branches = [new(fresh, 1d) { Trails = recorder?.Start }];

        foreach (RoundStep step in steps)
        {
            for (int i = 0; i < branches.Count; i++)
            {
                Ledger cleared = branches[i].Ledger.WithoutRemoved();
                if (!ReferenceEquals(cleared, branches[i].Ledger))
                    branches[i] = branches[i] with { Ledger = cleared };
            }

            // The game visits creatures in combat order, and each reader reads the state the ones before it left.
            foreach (CreatureId actor in start.Creatures.Select(c => c.Id))
            {
                if (takesPart?.Invoke(step, actor) == false)
                    continue;

                if (step == RoundStep.EnemyActions && start[actor].IsAlive)
                    MarkDead(branches, actor);

                foreach (IEffectReader reader in readers)
                {
                    // Stays null while the reader leaves every branch alone, which spares the merge.
                    BranchSet? next = null;

                    for (int i = 0; i < branches.Count; i++)
                    {
                        if (PauseAt(i))
                            yield return null;

                        Ledger ledger = branches[i].Ledger;
                        IReadOnlyList<ForecastEffect> effects = Read(reader, step, actor, ledger);

                        if (effects.Count == 0
                            && HasFallen(actor, ledger)
                            && Read(reader, step, actor, Standing(actor, ledger)) is
                            {
                                Count: > 0,
                            } missed)
                            effects = [OnceBack(actor, missed)];

                        // The fight ends with the last enemy, and the rest of the round never comes.
                        if (effects.Count == 0 || (canWin && !ledger.HasAlive(Side.Enemy)))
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

                        work.Push(ApplyAll(branches[i], effects, step, 1, next, actor));
                        yield return null;

                        // Later branches can still merge into these, so the set gets some room past the limit.
                        if (next.Branches.Count / 2 > maxBranches)
                        {
                            List<Branch> kept = Likeliest(next.Branches);
                            next = new BranchSet();
                            work.Push(Copy(kept, kept.Count, next));
                            yield return null;
                        }
                    }

                    if (next is not null)
                    {
                        branches = Likeliest(next.Branches);
                        work.Push(TrimHistories(branches));
                    }

                    yield return null;
                }
            }
        }

        Dictionary<CreatureId, CreatureForecast> creatures = new();

        foreach (CreatureId id in start.Creatures.Select(c => c.Id))
        {
            work.Push(Summarise(id, branches, leftOut.GetValueOrDefault(id) ?? [], creatures));
            yield return null;
        }

        if (recorder is not null)
        {
            work.Push(recorder.Write(start, branches));
            yield return null;
        }

        Result = new ForecastResult(branches, truncated, creatures)
        {
            Receipts = recorder?.Receipts ?? new Dictionary<CreatureId, Receipt>(),
        };
    }

    /// <summary>
    ///     Returns what <paramref name="reader"/> has happen, or what stands for it when that throws.
    /// </summary>
    private IReadOnlyList<ForecastEffect> Read(IEffectReader reader, RoundStep step, CreatureId actor, Ledger ledger)
    {
        try
        {
            return Listed(reader.Read(step, actor, ledger));
        }
        catch (Exception ex) when (onFault is not null)
        {
            return Missed(ex, step, ledger);
        }
    }

    /// <summary>
    ///     Reports <paramref name="fault"/>, and returns what stands for the effect that threw it. Nobody
    ///     knows whom that would have reached.
    /// </summary>
    private IReadOnlyList<ForecastEffect> Missed(Exception fault, RoundStep step, Ledger ledger)
    {
        onFault!(fault);
        return step == RoundStep.CardPlay
            ? [new NotPreviewed(FAULT)]
            : ledger.Creatures.Select(c => new LeaveOut(c.Id, FAULT)).ToList();
    }

    /// <summary>
    ///     Returns <paramref name="effects"/> of <paramref name="player"/>, who has died, for when
    ///     something has brought them back by then.
    /// </summary>
    private static Deferred OnceBack(CreatureId player, IReadOnlyList<ForecastEffect> effects)
    {
        return new Deferred(ledger => ledger[player].IsAlive ? effects : []);
    }

    /// <summary>
    ///     Whether a loop over branches pauses before the item at <paramref name="index"/>.
    /// </summary>
    internal static bool PauseAt(int index)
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
    ///     Returns the likeliest of <paramref name="branches"/>, up to the branch limit.
    /// </summary>
    private List<Branch> Likeliest(List<Branch> branches)
    {
        if (branches.Count <= maxBranches)
            return branches;

        truncated = true;
        return branches.OrderByDescending(b => b.Probability).Take(maxBranches).ToList();
    }

    /// <summary>
    ///     Drops the least likely histories from <paramref name="branches"/>. It runs once no more
    ///     branches can merge into them, because a likely history can arrive in many unlikely pieces.
    /// </summary>
    private static IEnumerator TrimHistories(List<Branch> branches)
    {
        for (int i = 0; i < branches.Count; i++)
        {
            Ledger trimmed = branches[i].Ledger.WithLikeliestHistories();

            if (!ReferenceEquals(trimmed, branches[i].Ledger))
            {
                branches[i] = branches[i] with { Ledger = trimmed };
                yield return null;
            }
            else if (PauseAt(i))
                yield return null;
        }
    }

    private void MarkLeftOut(CreatureId creature, string source)
    {
        leftOut[creature] = (leftOut.GetValueOrDefault(creature) ?? []).Append(source).Distinct().ToList();
    }

    /// <summary>
    ///     Marks whoever would feel it if <paramref name="dead"/> lived on, when something is left out about
    ///     it: everyone for an enemy, and their pet for a player. In the players' turn, a card that can't be
    ///     read isn't forecast at all.
    /// </summary>
    private void DoubtDeath(CreatureState dead, Ledger ledger)
    {
        if (!leftOut.TryGetValue(dead.Id, out IReadOnlyList<string>? sources))
            return;

        foreach (CreatureState other in ledger.Creatures.Where(c => dead.Side == Side.Enemy || c.OwnerId == dead.Id))
        {
            foreach (string source in sources.Except(leftOut.GetValueOrDefault(other.Id) ?? []))
                MarkLeftOut(other.Id, source);
        }
    }

    /// <summary>
    ///     Records in each branch where <paramref name="actor"/> is dead that it died before it could act.
    ///     One that lay dead before the round began still makes its move, which brings it back.
    /// </summary>
    private static void MarkDead(List<Branch> branches, CreatureId actor)
    {
        for (int i = 0; i < branches.Count; i++)
        {
            CreatureState state = branches[i].Ledger[actor];
            if (state.IsAlive)
                continue;

            state = state with { DeathBeforeActingChance = 1d };
            branches[i] = branches[i] with { Ledger = branches[i].Ledger.With(state) };
        }
    }

    /// <summary>
    ///     Adds one creature's summary over every outcome to <paramref name="summaries"/>.
    /// </summary>
    private static IEnumerator Summarise(
        CreatureId id,
        List<Branch> outcomes,
        IReadOnlyList<string> notPreviewed,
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

        summaries[id] = tally.Summary() with { NotPreviewed = notPreviewed };
    }

    /// <summary>
    ///     Copies a reader's effects, so the reader does its work now and can reuse its list. Most reads
    ///     return an empty collection, which needs no copy. Too many effects end the run.
    /// </summary>
    private IReadOnlyList<ForecastEffect> Listed(IEnumerable<ForecastEffect> effects)
    {
        if (effects.TryGetNonEnumeratedCount(out int count) && count == 0)
            return [];

        List<ForecastEffect> listed = effects.Take(ForecastRunner.MAX_EFFECTS + 1).ToList();
        if (listed.Count <= ForecastRunner.MAX_EFFECTS)
            return listed;

        steps = ForecastRunner.MAX_STEPS;
        return [];
    }

    /// <summary>
    ///     Applies <paramref name="effects"/> in order to a branch, and adds every branch that comes of it
    ///     to <paramref name="output"/>. They are what <paramref name="actor"/> does, or an answer when
    ///     that is <see langword="null"/>.
    /// </summary>
    private IEnumerator ApplyAll(
        Branch branch,
        IReadOnlyList<ForecastEffect> effects,
        RoundStep step,
        int depth,
        BranchSet output,
        CreatureId? actor = null
    )
    {
        if (IsTooDeep(depth))
            yield break;

        if (effects.Count == 0)
            output.Add(branch);

        IReadOnlyList<Branch> branches = [branch];

        for (int i = 0; i < effects.Count; i++)
        {
            bool last = i == effects.Count - 1;
            BranchSet next = last ? output : new BranchSet();

            foreach (Branch current in branches)
            {
                try
                {
                    Apply(current, effects[i], step, depth, next, actor);
                }
                catch (Exception ex) when (onFault is not null)
                {
                    // The output is still empty, because that comes last.
                    work.Push(ApplyAll(current, Missed(ex, step, current.Ledger), step, depth + 1, next, actor));
                }

                yield return null;
            }

            // The caller limits the output, once every branch that can reach it has.
            if (last)
                yield break;

            List<Branch> kept = Likeliest(next.Branches);
            work.Push(TrimHistories(kept));
            yield return null;

            branches = kept;
        }
    }

    /// <summary>
    ///     Applies the <paramref name="answers"/> to what <paramref name="actor"/> has done so far, and then
    ///     the <paramref name="rest"/> of that.
    /// </summary>
    private IEnumerator ApplyAfter(
        Branch branch,
        IReadOnlyList<ForecastEffect> answers,
        Hit rest,
        RoundStep step,
        int depth,
        BranchSet output,
        CreatureId? actor
    )
    {
        BranchSet answered = new();
        work.Push(ApplyAll(branch, answers, step, depth, answered));
        yield return null;

        foreach (Branch next in Likeliest(answered.Branches))
        {
            work.Push(ApplyAll(next, [rest], step, depth, output, actor));
            yield return null;
        }
    }

    private void MarkPart()
    {
        for (int i = 0; i < events.Count; i++)
        {
            if (events[i] is HitLanded landed)
                events[i] = landed with { IsPart = true };
        }
    }

    /// <summary>
    ///     Applies the <paramref name="answers"/> to a hit, and then what <paramref name="then"/> makes of
    ///     what it did.
    /// </summary>
    private IEnumerator ApplyThen(
        Branch branch,
        IReadOnlyList<ForecastEffect> answers,
        IReadOnlyList<LedgerEvent> did,
        Func<IReadOnlyList<LedgerEvent>, Ledger, IReadOnlyList<ForecastEffect>> then,
        RoundStep step,
        int depth,
        BranchSet output,
        CreatureId? actor
    )
    {
        BranchSet answered = new();
        work.Push(ApplyAll(branch, answers, step, depth, answered));
        yield return null;

        foreach (Branch next in Likeliest(answered.Branches))
        {
            work.Push(ApplyAll(next, then(did, next.Ledger), step, depth, output, actor));
            yield return null;
        }
    }

    /// <summary>
    ///     Applies one effect to a branch. The branches that come of it reach <paramref name="output"/>
    ///     now, or once the work this pushes has finished.
    /// </summary>
    private void Apply(
        Branch branch,
        ForecastEffect effect,
        RoundStep step,
        int depth,
        BranchSet output,
        CreatureId? actor
    )
    {
        Ledger ledger = branch.Ledger;
        IReadOnlyList<Trails>? trails = branch.Trails;
        events.Clear();

        if (FallenTargetOf(effect, ledger) is
            { } fallen)
        {
            output.Add(Endure(branch, fallen, [effect], step, depth));
            return;
        }

        switch (effect)
        {
            case RandomChoice choice:
                IReadOnlyList<CreatureId> candidates = choice.Candidates(ledger);

                if (candidates.Count == 0)
                {
                    output.Add(branch);
                    return;
                }

                if (ledger.JoinedBy is
                    { } newcomer)
                {
                    foreach (CreatureId candidate in candidates)
                        MarkLeftOut(candidate, newcomer);
                }

                Branch share = branch with { Probability = branch.Probability / candidates.Count };
                List<IReadOnlyList<ForecastEffect>> results = candidates.Select(c => Listed(choice.Then(c))).ToList();

                // The last item pushed runs first, so the candidates go on in reverse.
                for (int i = results.Count - 1; i >= 0; i--)
                    work.Push(ApplyAll(share, results[i], step, depth + 1, output, actor));

                return;

            case Deferred deferred:
                IReadOnlyList<ForecastEffect> resolved = Listed(deferred.Resolve(ledger));

                // What a player who has died no longer does still goes on for them.
                if (resolved.Count == 0
                    && actor is
                        { } player
                    && HasFallen(player, ledger))
                    output.Add(Endure(branch, player, [deferred], step, depth));
                else
                    work.Push(ApplyAll(branch, resolved, step, depth + 1, output, actor));

                return;

            case Outlived
            {
                Hit: var landed,
            }:
                output.Add(
                    HasFallen(landed.Creature, ledger)
                        ? Endure(branch, landed.Creature, Answers(landed, step, branch), step, depth)
                        : branch
                );
                return;

            case NotPreviewed unknown:
                NotPreviewed = unknown.Source;
                work.Clear();
                return;

            case Hit { Then: null } whole when TakesOver?.Invoke(whole, step, actor is null, ledger) is
                { } parts:
                work.Push(ApplyAll(branch, parts, step, depth + 1, output, actor));
                return;

            case Hit hit:
                events.AddRange(hit.Earlier);

                // The game leaves a dealer that dies partway through with all its powers until the attack is over.
                CreatureState? spent = hit.Earlier.Count > 0
                    && hit.Requests[0].Dealer is
                        { } dealer
                    && ledger[dealer].Hp == 0
                        ? ledger[dealer]
                        : null;
                if (spent is not null)
                    ledger = ledger.With(spent with { Hp = 1 });

                for (int i = 0; i < hit.Requests.Count; i++)
                {
                    DamageRequest request = hit.Requests[i];
                    Ledger before = ledger;

                    if (HasFallen(request.Target, ledger))
                    {
                        Branch endured = Endure(
                            branch with { Ledger = ledger, Trails = trails },
                            request.Target,
                            [new Hit(request)],
                            step,
                            depth
                        );
                        (ledger, trails) = (endured.Ledger, endured.Trails);
                        continue;
                    }

                    ledger = resolver.Resolve(ledger, request, ledger[request.Target].IsAlive ? events : []);
                    if (hit.Then is not null)
                        MarkPart();

                    trails = recorder?.Record(trails!, request, step, before, ledger);

                    if (i < hit.Requests.Count - 1 && AnswersAhead(ledger) is { Count: > 0 } ahead)
                    {
                        Hit rest = new(hit.Requests.Skip(i + 1).ToList()) { Earlier = [.. events] };
                        Branch hurt = branch with { Ledger = Settled(ledger), Trails = trails };
                        work.Push(ApplyAfter(hurt, ahead, rest, step, depth + 1, output, actor));
                        return;
                    }
                }

                ledger = Settled(ledger);

                // The game takes the dead away last, once everything has answered the hit itself.
                List<LedgerEvent> deaths = events.FindAll(e => e is Died);

                if (deaths.Count > 0)
                {
                    events.RemoveAll(e => e is Died);
                    events.AddRange(deaths);
                }

                break;

                Ledger Settled(Ledger after)
                {
                    return spent is null ? after : after.With(after[spent.Id] with { Hp = 0 });
                }

            case GainBlock gain:
                if (gain.Amount > 0 && ledger[gain.Target].IsAlive)
                {
                    CreatureState target = ledger[gain.Target];
                    if (step < RoundStep.EnemyActions)
                        target = target.WithHistories(h => h with { BlockArriving = h.BlockArriving + gain.Amount });

                    ledger = ledger.With(target with { Block = target.Block + gain.Amount });
                    events.Add(new BlockGained(gain.Target, gain.Amount, gain.Shared) { Source = gain.Source });
                }

                break;

            case Heal heal:
                CreatureState healed = ledger[heal.Target];
                int regained = Math.Min(heal.Amount, healed.MaxHp - healed.Hp);

                if (healed.IsAlive || heal.Revives)
                    events.Add(new Healed(heal.Target, heal.Amount, !healed.IsAlive));

                if ((healed.IsAlive || heal.Revives) && regained > 0)
                {
                    // What it took to kill the creature no longer matters once it is back.
                    if (!healed.IsAlive)
                        healed = healed.WithHistories(h => h with { Aftermath = default(Aftermath) });

                    ledger = ledger.With(healed.WithHpLost(-regained, heal.Source));
                }

                break;

            case ClearBlock clear:
                if (ledger[clear.Target].Block > clear.Keep)
                {
                    CreatureState target = ledger[clear.Target];
                    int cleared = target.Block - clear.Keep;
                    if (step < RoundStep.EnemyActions)
                        target = target.WithHistories(h => h.WithBlockCleared(cleared));

                    ledger = ledger.With(target with { Block = clear.Keep });
                }

                break;

            case ChangePower change:
                if (change.Delta != 0 && ledger[change.Target].IsAlive)
                {
                    CreatureState changed = ledger[change.Target];
                    if (change.Removes)
                    {
                        changed = changed with
                        {
                            Removed = changed.Removed.SetItem(change.PowerId, changed.PowerAmount(change.PowerId)),
                        };
                    }

                    ledger = ledger.With(changed.WithPowerDelta(change.PowerId, change.Delta));
                    events.Add(
                        new PowerChanged(change.Target, change.PowerId, change.Delta, change.Applier, change.Removes)
                    );
                }

                break;

            case ReplaceMove replaced:
                ledger = ledger.With(ledger[replaced.Target] with { NewMove = replaced.Move });
                break;

            case ChangeOrbs held:
                ledger = ledger.With(ledger[held.Target] with { Orbs = held.Orbs });
                break;

            case Leave gone:
                ledger = ledger.With(ledger[gone.Target] with { HasLeft = true });
                break;

            case SetMaxHp set:
                CreatureState resized = ledger[set.Target];
                resized = resized.WithHpLost(Math.Max(0, resized.Hp - set.Amount), null);
                ledger = ledger.With(resized with { MaxHp = set.Amount });
                break;

            case LeaveOut missed:
                MarkLeftOut(missed.Target, missed.Source);
                if (step != RoundStep.CardPlay && ledger[missed.Target] is { IsAlive: false } dead)
                    DoubtDeath(dead, ledger);

                break;

            case Spare:
                break;

            case Join joined:
                ledger = ledger.WithJoined(joined.Source);
                break;

            case GainMaxHp more:
                if (ledger[more.Target] is
                    {
                        IsAlive: true,
                    } raised)
                {
                    raised = raised.WithHpLost(-more.Amount, more.Source);
                    ledger = ledger.With(raised with { MaxHp = raised.MaxHp + more.Amount });
                }

                break;

            case Kill kill:
                if (ledger[kill.Target] is
                    {
                        IsAlive: true, Hp: var left,
                    })
                {
                    (ledger, _) = DamageResolver.LoseHp(ledger, kill.Target, left, kill.Source, events, kill.Forced);
                    CreatureState killed = ledger[kill.Target];

                    // A summon that goes with its owner would have stood with them.
                    if (players.Contains(killed.Id))
                        killed = killed.WithAftermath(-left, kill.Above ?? left);
                    else if (killed.OwnerId is
                                 { } owner
                             && HasFallen(owner, ledger))
                        killed = killed.WithAftermath(-left, left);

                    ledger = ledger.With(killed);
                }

                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(effect),
                    effect,
                    "The runner has no rule for this effect."
                );
        }

        if (effect is not Hit)
            trails = recorder?.Record(trails!, effect, step, branch.Ledger, ledger);

        Branch applied = branch with { Ledger = ledger, Trails = trails };
        List<ForecastEffect>? reactions = null;

        foreach (LedgerEvent raised in events)
        {
            LedgerEvent change = actor is null || (raised is Died && effect is Hit)
                ? raised with { IsAnswer = true }
                : raised;
            if (change is Died died && step != RoundStep.CardPlay)
                DoubtDeath(ledger[died.Creature], ledger);

            foreach (IReactiveReader reactor in reactors)
            {
                IReadOnlyList<ForecastEffect> listed = Listed(reactor.React(change, step, ledger));
                if (listed.Count > 0)
                    (reactions ??= new List<ForecastEffect>()).AddRange(listed);
            }
        }

        foreach (LedgerEvent change in events)
        {
            if (change is not HitLanded killer || !HasFallen(killer.Creature, ledger))
                continue;

            int past = ledger[killer.Creature].Histories[0].Aftermath.Overkill;
            (reactions ??= new List<ForecastEffect>()).Add(new Outlived(killer with { HpLost = killer.HpLost + past }));
        }

        if (effect is Hit { Then: { } then })
        {
            work.Push(ApplyThen(applied, reactions ?? [], [.. events], then, step, depth + 1, output, actor));
            return;
        }

        if (reactions is null)
            output.Add(applied);
        else
            work.Push(ApplyAll(applied, reactions, step, depth + 1, output));
    }

    /// <summary>
    ///     Returns what answers the last hit in <see cref="events"/> before the next creature is hit, and
    ///     marks that hit when anything does.
    /// </summary>
    private List<ForecastEffect> AnswersAhead(Ledger ledger)
    {
        int at = events.FindLastIndex(e => e is HitLanded);
        if (at < 0 || events[at] is not HitLanded { IsAnsweredAhead: false } hit)
            return [];

        List<ForecastEffect> answers = reactors.SelectMany(r => Listed(r.ReactAhead(hit, ledger))).ToList();
        if (answers.Count > 0)
            events[at] = hit with { IsAnsweredAhead = true };

        return answers;
    }

    /// <summary>
    ///     Whether <paramref name="creature"/> is a player who has died in this round.
    /// </summary>
    private bool HasFallen(CreatureId creature, Ledger ledger)
    {
        return players.Contains(creature) && ledger[creature].Hp == 0;
    }

    /// <summary>
    ///     Returns the player that <paramref name="effect"/> is for, when they have died and it doesn't
    ///     bring them back.
    /// </summary>
    private CreatureId? FallenTargetOf(ForecastEffect effect, Ledger ledger)
    {
        CreatureId? target = effect switch
        {
            GainBlock gain => gain.Target,
            Heal
            {
                Revives: false,
            } heal => heal.Target,
            ClearBlock clear => clear.Target,
            ChangePower change => change.Target,
            ChangeOrbs held => held.Target,
            Kill kill => kill.Target,
            _ => null,
        };
        return target is
                { } player
            && HasFallen(player, ledger)
                ? player
                : null;
    }

    /// <summary>
    ///     Returns <paramref name="ledger"/> with a player who has died back on their feet, for a reader
    ///     to say what they would still go through.
    /// </summary>
    private static Ledger Standing(CreatureId player, Ledger ledger)
    {
        return ledger.WithStanding(player, 1);
    }

    /// <summary>
    ///     Puts a player who has died through what <paramref name="effects"/> would still do to them.
    ///     Nobody else feels any of it.
    /// </summary>
    private Branch Endure(
        Branch branch,
        CreatureId player,
        IEnumerable<ForecastEffect> effects,
        RoundStep step,
        int depth
    )
    {
        if (IsTooDeep(depth))
            return branch;

        foreach (ForecastEffect effect in effects)
        {
            CreatureState fallen = branch.Ledger[player];

            switch (effect)
            {
                case Deferred deferred:
                    branch = Endure(branch, player, deferred.Resolve(Standing(player, branch.Ledger)), step, depth + 1);
                    break;

                case Hit hit:
                    foreach (DamageRequest request in hit.Requests.Where(r => r.Target == player))
                    {
                        List<LedgerEvent> answered = [];
                        Ledger after = resolver.Resolve(branch.Ledger, request, answered);
                        branch = new Branch(after, branch.Probability)
                        {
                            Trails = recorder?.Record(branch.Trails!, request, step, branch.Ledger, after),
                        };

                        foreach (LedgerEvent change in answered)
                            branch = Endure(branch, player, Answers(change, step, branch), step, depth + 1);
                    }

                    break;

                case Kill kill when kill.Target == player
                    && kill.Above is
                        { } above:
                    Change(fallen.WithAftermath(0, above));
                    break;

                case Heal heal when heal.Target == player:
                    Change(fallen.WithAftermath(-heal.Amount));
                    break;

                case GainBlock gain when gain.Target == player:
                    Change(fallen with { Block = fallen.Block + gain.Amount });
                    break;

                case ClearBlock clear when clear.Target == player:
                    Change(fallen with { Block = Math.Min(fallen.Block, clear.Keep) });
                    break;

                case ChangePower change when change.Target == player:
                    Change(fallen.WithPowerDelta(change.PowerId, change.Delta));
                    break;

                case ChangeOrbs held when held.Target == player:
                    Change(fallen with { Orbs = held.Orbs });
                    break;
            }

            void Change(CreatureState now)
            {
                Ledger after = branch.Ledger.With(now);
                branch = branch with
                {
                    Ledger = after, Trails = recorder?.Record(branch.Trails!, effect, step, branch.Ledger, after),
                };
            }
        }

        return branch;
    }

    /// <summary>
    ///     Returns what answers <paramref name="change"/> to a player who has died, had they stood.
    /// </summary>
    private List<ForecastEffect> Answers(LedgerEvent change, RoundStep step, Branch branch)
    {
        return reactors.SelectMany(r => r.React(change, step, Standing(change.Creature, branch.Ledger))).ToList();
    }

    /// <summary>
    ///     Whether effects have nested too far, which ends the run. Each may set off the next one
    ///     for ever.
    /// </summary>
    private bool IsTooDeep(int depth)
    {
        if (depth <= ForecastRunner.MAX_DEPTH)
            return false;

        steps = ForecastRunner.MAX_STEPS;
        return true;
    }
}
