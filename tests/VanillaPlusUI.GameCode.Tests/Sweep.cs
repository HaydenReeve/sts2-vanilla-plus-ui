using System;
using System.Collections.Generic;
using System.Linq;

using Xunit;
using Xunit.Abstractions;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Runs one comparison for each of many models, and fails once at the end with every forecast that
///     was wrong.
/// </summary>
internal static class Sweep
{
    /// <summary>
    ///     Compares a round for each of <paramref name="held"/>, and writes down what the forecast refused
    ///     or left out. <paramref name="compare"/> returns <see langword="null"/> where there is nothing
    ///     to compare. It fails when fewer than <paramref name="minimum"/> rounds were, because a forecast
    ///     that refuses everything is never wrong.
    /// </summary>
    public static void Check<T>(
        ITestOutputHelper output,
        int minimum,
        IEnumerable<T> held,
        Func<T, Comparison?> compare
    )
    {
        List<string> wrong = [];
        Dictionary<string, int> counts = new();
        int receipts = 0;

        foreach (T item in held)
        {
            string name = item is Type type ? type.Name : $"{item}";
            string found;

            try
            {
                Comparison? comparison = compare(item);
                found = comparison switch
                {
                    null => "unplayable",
                    {
                        Refused: not null,
                    } => "refused",
                    {
                        Unread.Count: > 0,
                    } => "left something out",
                    _ => "compared",
                };
                receipts += comparison?.Receipts ?? 0;
                wrong.AddRange(comparison?.Differences.Select(d => $"{name} {d}") ?? []);

                if (found != "compared")
                {
                    output.WriteLine(
                        $"{name}: {found} {comparison?.Refused} {string.Join(", ", comparison?.Unread ?? [])}"
                    );
                }
            }
            catch (GameStoppedException e)
            {
                found = "stopped the game";
                output.WriteLine($"{name}: {found}, {string.Join(" ", e.Message.Split("\n").Take(4))}");
            }
            catch (Exception e)
            {
                found = "failed";
                wrong.Add($"{name}: {e}");
            }

            counts[found] = counts.GetValueOrDefault(found) + 1;
        }

        output.WriteLine($"TOTAL {string.Join(", ", counts.Select(c => $"{c.Value} {c.Key}"))}, {receipts} receipts");
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.InRange(counts.GetValueOrDefault("compared"), minimum, int.MaxValue);
    }
}
