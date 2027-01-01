using System;
using System.Collections.Generic;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;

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

    /// <summary>
    ///     How many branches a forecast keeps unless told otherwise. It holds every outcome of eight equal
    ///     hits on random targets among five enemies, and bounds the memory a forecast holds at once.
    /// </summary>
    public const int MAX_BRANCHES = 512;

    /// <summary>
    ///     How many effects one reader may return for one branch. The attack with the most hits is far
    ///     below this.
    /// </summary>
    public const int MAX_EFFECTS = 1_000;

    /// <summary>
    ///     How much work one forecast may do, counted in the steps between two looks at the time. Each
    ///     step adds a few branches at most, so this bounds the memory too.
    /// </summary>
    public const int MAX_STEPS = 100_000;

    private readonly int maxBranches;
    private readonly IReactiveReader[] reactors;
    private readonly IEffectReader[] readers;

    private readonly DamageResolver resolver;

    /// <summary>
    ///     What hears of an exception in one effect of a round, which then only leaves that effect out: a
    ///     card has no preview, and every creature is marked. Without it, the exception ends the run.
    /// </summary>
    public Action<Exception>? OnFault { get; init; }

    /// <summary>
    ///     Returns what becomes of a hit that a mod takes over, or <see langword="null"/> when none does.
    /// </summary>
    public Func<Hit, RoundStep, bool, Ledger, IReadOnlyList<ForecastEffect>?>? TakesOver { get; init; }

    /// <summary>
    ///     Creates a runner over the game's damage resolution and the registered readers.
    /// </summary>
    public ForecastRunner(
        DamageResolver resolver,
        IReadOnlyList<IEffectReader> readers,
        IReadOnlyList<IReactiveReader> reactors,
        int maxBranches = MAX_BRANCHES
    )
    {
        this.resolver = resolver;
        this.readers = [.. readers];
        this.reactors = [.. reactors];
        this.maxBranches = maxBranches;
    }

    /// <summary>
    ///     Runs <paramref name="steps"/> from <paramref name="start"/> and returns every outcome with its
    ///     chance.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     A reader's effects nest deeper than <see cref="MAX_DEPTH"/>, or the run reached another limit.
    /// </exception>
    public ForecastResult Run(Ledger start, IEnumerable<RoundStep> steps)
    {
        ForecastRun run = Start(start, steps);
        run.Advance(TimeSpan.MaxValue);
        return run.Result ?? throw new InvalidOperationException("The forecast reached a limit.");
    }

    /// <summary>
    ///     Starts a forecast of <paramref name="steps"/> from <paramref name="start"/> for the caller to
    ///     advance. <paramref name="notPreviewed"/> holds each creature's
    ///     <see cref="CreatureForecast.NotPreviewed"/>, with no entry for a creature that has none.
    ///     <paramref name="canWin"/> is whether the round ends once every enemy is dead.
    ///     <paramref name="takesPart"/> says which creatures act at a step, or every one does.
    ///     <paramref name="recorder"/> writes receipts as well, when this runner's
    ///     <see cref="DamageResolver"/> reads the game through it.
    /// </summary>
    public ForecastRun Start(
        Ledger start,
        IEnumerable<RoundStep> steps,
        IReadOnlyDictionary<CreatureId, IReadOnlyList<string>>? notPreviewed = null,
        bool canWin = true,
        Func<RoundStep, CreatureId, bool>? takesPart = null,
        ReceiptRecorder? recorder = null
    )
    {
        return new ForecastRun(
            resolver,
            readers,
            reactors,
            maxBranches,
            start,
            steps,
            notPreviewed,
            canWin,
            takesPart,
            recorder,
            OnFault
        ) { TakesOver = TakesOver };
    }
}
