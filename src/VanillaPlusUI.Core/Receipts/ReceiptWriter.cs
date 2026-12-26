using System.Collections.Generic;
using System.Linq;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     Writes the receipt of the worst way the round can go for the creature. Each way added then
///     counts towards how likely its lines are.
/// </summary>
internal sealed class ReceiptWriter
{
    /// <summary>
    ///     How many ways a receipt keeps, which bounds the work of <see cref="RoundInPlay"/>.
    /// </summary>
    private const int MOST_WAYS = 64;

    private readonly int block;
    private readonly double[] chances;
    private readonly int hp;
    private readonly List<ReceiptLine> lines;

    /// <summary>
    ///     How many times the same thing must happen for the round to have each line.
    /// </summary>
    private readonly int[] needed;

    private readonly IReadOnlyDictionary<Trail, double> ways;
    private readonly Trail worst;

    /// <summary>
    ///     Creates a writer for the worst of <paramref name="ways"/>, which come with the weight of each.
    ///     The creature has <paramref name="hp"/> and <paramref name="block"/> before them.
    /// </summary>
    public ReceiptWriter(int hp, int block, IReadOnlyDictionary<Trail, double> ways)
    {
        this.hp = hp;
        this.block = block;
        this.ways = ways;
        worst = Worst(hp, ways);
        lines = Joined(worst.Lines);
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
        return new Receipt(hp, block, lines.Select((l, i) => l with { Chance = chances[i] }).ToList())
        {
            Ways = ways.Count <= MOST_WAYS
                ? ways
                : ways
                    .OrderByDescending(w => w.Value)
                    .Take(MOST_WAYS)
                    .Append(KeyValuePair.Create(worst, ways[worst]))
                    .DistinctBy(w => w.Key)
                    .ToDictionary(),
        };
    }

    /// <summary>
    ///     Returns the way that leaves the least HP. Among those that kill, it is the one that would take
    ///     the most HP or block to live through. Among those that are as bad, it is the one whose hits
    ///     leave the least block, and then the likeliest.
    /// </summary>
    private static Trail Worst(int hp, IReadOnlyDictionary<Trail, double> ways)
    {
        // Most creatures come through a round in one way.
        return ways.Count == 1
            ? ways.First().Key
            : ways
                .OrderBy(w => w.Key.EndFrom(hp))
                .ThenByDescending(w => w.Key.Aftermath.Overkill)
                .ThenBy(w => w.Key.Lines.LastOrDefault(l => l.MeetsBlock)?.BlockAfter ?? int.MaxValue)
                .ThenByDescending(w => w.Value)
                .First()
                .Key;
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
            OthersBlock = first.OthersBlock + next.OthersBlock,
            HpAfter = next.HpAfter,
            BlockAfter = next.BlockAfter,
            HpModifiers = Modifier.Totals(first.HpModifiers.Concat(next.HpModifiers)),
        };
    }
}
