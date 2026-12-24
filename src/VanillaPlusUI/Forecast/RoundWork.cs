using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     All that the display needs of one round, worked out a slice at a time: the forecast, and then
///     the receipt of the worst way it can go for each creature that it can cost HP or bring block.
/// </summary>
internal sealed class RoundWork
{
    private readonly Func<CreatureId?, ForecastRun?> start;
    private readonly Dictionary<CreatureId, Receipt> worst = new();

    private Queue<CreatureId>? left;
    private ForecastRun? run;

    /// <summary>
    ///     The finished round, or <see langword="null"/> when there is no forecast of it.
    /// </summary>
    public ForecastResult? Result { get; private set; }

    /// <inheritdoc cref="ForecastRun.Refused"/>
    public Refusal? Refused { get; private set; }

    /// <summary>
    ///     Creates the work for the round that <paramref name="start"/> forecasts, with a creature's
    ///     receipt when it is given one.
    /// </summary>
    public RoundWork(Func<CreatureId?, ForecastRun?> start)
    {
        this.start = start;
    }

    /// <summary>
    ///     Works for about <paramref name="budget"/>, and returns whether everything is done. It starts
    ///     one forecast at most.
    /// </summary>
    public bool Advance(TimeSpan budget)
    {
        run ??= start(left?.Peek());
        if (run is not null && !ForecastService.Advance(run, budget))
            return false;

        if (left is null)
        {
            Result = run?.Result;
            Refused = run?.Refused;
            left = new Queue<CreatureId>(
                Result
                    ?.Creatures.Where(c => c.Value.Outcomes.Any(o => o.Loss > 0 || o.BlockArriving > 0))
                    .Select(c => c.Key)
                ?? []
            );
        }
        else if (run?.Result?.Receipt is
                 { } receipt)
            worst[left.Dequeue()] = receipt;
        else
            left.Dequeue();

        run = null;
        if (left.Count > 0)
            return false;

        Result = Result is null ? null : Result with { Worst = worst };
        return true;
    }
}
