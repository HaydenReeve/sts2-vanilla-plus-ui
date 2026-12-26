using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     Writes the receipt of the worst way the round can go for the creature. Each way added then
///     counts towards how likely its lines are.
/// </summary>
internal sealed class ReceiptWriter
{
    private readonly double[] chances;
    private readonly List<ReceiptLine> lines;

    /// <summary>
    ///     How many times the same thing must happen for the round to have each line.
    /// </summary>
    private readonly int[] needed;

    private readonly CreatureState start;

    /// <summary>
    ///     Creates a writer for the worst of <paramref name="ways"/>, which come with the weight of each.
    /// </summary>
    public ReceiptWriter(CreatureState start, IReadOnlyDictionary<Trail, double> ways)
    {
        this.start = start;
        lines = Joined(Worst(start, ways).Lines);
        needed = lines
            .Select((line, i) => lines.Take(i + 1).Where(l => SameThing.Rule.Equals(l, line)).Sum(l => l.Times))
            .ToArray();
        chances = new double[lines.Count];
    }

    /// <summary>
    ///     Counts <paramref name="way"/>, which has the chance <paramref name="chance"/>. The chances of
    ///     the ways the forecast dropped are in none, so then nothing comes to certain.
    /// </summary>
    public void Add(Trail way, double chance)
    {
        ILookup<ReceiptLine, ReceiptLine> things = way.Lines.ToLookup(l => l, SameThing.Rule);

        for (int i = 0; i < lines.Count; i++)
        {
            if (things[lines[i]].Count() >= needed[i])
                chances[i] += chance;
        }
    }

    /// <summary>
    ///     Returns the receipt, once every way has been added.
    /// </summary>
    public Receipt Finish()
    {
        return new Receipt(start.Hp, start.Block, lines.Select((l, i) => l with { Chance = chances[i] }).ToList());
    }

    /// <summary>
    ///     Returns the way that leaves the least HP. Among those that kill, it is the one that would take
    ///     the most HP or block to live through, and among those that are as bad, the likeliest.
    /// </summary>
    private static Trail Worst(CreatureState start, IReadOnlyDictionary<Trail, double> ways)
    {
        return ways
            .OrderBy(w => EndOf(start, w.Key))
            .ThenByDescending(w => w.Key.Aftermath.Overkill)
            .ThenByDescending(w => w.Value)
            .First()
            .Key;
    }

    private static int EndOf(CreatureState start, Trail way)
    {
        return way.Lines.LastOrDefault()?.HpAfter ?? start.Hp;
    }

    /// <summary>
    ///     Returns <paramref name="lines"/> with each run of the same thing as one line.
    /// </summary>
    private static List<ReceiptLine> Joined(IEnumerable<ReceiptLine> lines)
    {
        List<ReceiptLine> joined = [];

        foreach (ReceiptLine line in lines)
        {
            if (joined is [.., { } last] && SameThing.Rule.Equals(last, line))
                joined[^1] = Join(last, line);
            else
                joined.Add(line);
        }

        return joined;
    }

    private static ReceiptLine Join(ReceiptLine first, ReceiptLine next)
    {
        return first with
        {
            Times = first.Times + next.Times,
            HpChange = first.HpChange + next.HpChange,
            BlockChange = first.BlockChange + next.BlockChange,
            Overkill = first.Overkill + next.Overkill,
            HpAfter = next.HpAfter,
            BlockAfter = next.BlockAfter,
            HpModifiers = Modifier.Totals(first.HpModifiers.Concat(next.HpModifiers)),
        };
    }
}
