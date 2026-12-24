using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     Writes a receipt out of every way the round can go for the creature. It tells one of them, then
///     each way added counts towards how likely the lines of that one are, and what else can happen.
/// </summary>
internal sealed class ReceiptWriter
{
    private readonly double[] blockChances;
    private readonly double[] chances;

    /// <summary>
    ///     The last line of each line's moment, which holds the HP and block the moment ends on.
    /// </summary>
    private readonly ReceiptLine[] ends;

    private readonly double[] hpChances;
    private readonly List<ReceiptLine> lines;

    /// <summary>
    ///     How many times the same thing must happen for the round to have each line.
    /// </summary>
    private readonly int[] needed;

    private readonly Dictionary<ReceiptLine, (ReceiptLine Line, double Chance, double Best)> others = new(
        SameThing.Rule
    );

    private readonly CreatureState start;
    private readonly ILookup<ReceiptLine, ReceiptLine> told;

    /// <summary>
    ///     Creates a writer for the outcome <paramref name="shown"/>, or for the worst way when it is
    ///     <see langword="null"/>, out of <paramref name="ways"/> with the weight of each.
    /// </summary>
    public ReceiptWriter(CreatureState start, IReadOnlyDictionary<Trail, double> ways, HpOutcome? shown)
    {
        this.start = start;
        Trail way = shown is null ? Worst(start, ways) : Told(start, ways, shown);
        told = way.Lines.ToLookup(l => l, SameThing.Rule);
        lines = Joined(way.Lines);
        needed = lines
            .Select((line, i) => lines.Take(i + 1).Where(l => SameThing.Rule.Equals(l, line)).Sum(l => l.Times))
            .ToArray();
        ends = lines.Select(line => lines.Last(l => l.Moment == line.Moment)).ToArray();
        chances = new double[lines.Count];
        hpChances = new double[lines.Count];
        blockChances = new double[lines.Count];
    }

    /// <summary>
    ///     Counts <paramref name="way"/>, which has the chance <paramref name="chance"/>. The chances of
    ///     the ways the forecast dropped are in none, so then nothing comes to certain.
    /// </summary>
    public void Add(Trail way, double chance)
    {
        ILookup<ReceiptLine, ReceiptLine> things = way.Lines.ToLookup(l => l, SameThing.Rule);
        Score(way, things, chance);
        Collect(things, chance);
    }

    public Receipt Finish()
    {
        return new Receipt(
            start.Hp,
            start.Block,
            lines
                .Select((line, i) => line with
                    {
                        Chance = chances[i],
                        HpCertain = HpOutcome.IsCertain(hpChances[i]),
                        BlockCertain = HpOutcome.IsCertain(blockChances[i]),
                    }
                )
                .ToList(),
            others.Values.OrderByDescending(o => o.Chance).Select(o => o.Line with { Chance = o.Chance }).ToList()
        );
    }

    /// <summary>
    ///     Returns the likeliest way that ends as the bar shows, or on the same HP when the forecast
    ///     dropped every one of those.
    /// </summary>
    private static Trail Told(CreatureState start, IReadOnlyDictionary<Trail, double> ways, HpOutcome shown)
    {
        List<Trail> likeliest = ways
            .Where(w => EndOf(start, w.Key) == shown.Hp)
            .OrderByDescending(w => w.Value)
            .Select(w => w.Key)
            .ToList();
        History bar = new([.. shown.HpLosses], shown.BlockArriving, default(Aftermath), 1d);
        return likeliest.Find(w => w.Past.Aftermath.Overkill == shown.Overkill
                && bar.HasBreakdownOf(w.Past with { Aftermath = default(Aftermath) })
            )
            ?? likeliest[0];
    }

    /// <summary>
    ///     Returns the way that leaves the least HP. Among those that kill, it is the one that would take
    ///     the most HP or block to live through, and among those that are as bad, the likeliest.
    /// </summary>
    private static Trail Worst(CreatureState start, IReadOnlyDictionary<Trail, double> ways)
    {
        return ways
            .OrderBy(w => EndOf(start, w.Key))
            .ThenByDescending(w => w.Key.Past.Aftermath.Overkill)
            .ThenByDescending(w => w.Value)
            .First()
            .Key;
    }

    private static int EndOf(CreatureState start, Trail way)
    {
        return way.Lines.LastOrDefault()?.HpAfter ?? start.Hp;
    }

    /// <summary>
    ///     Adds <paramref name="chance"/> to each line that <paramref name="way"/> has too.
    /// </summary>
    private void Score(Trail way, ILookup<ReceiptLine, ReceiptLine> things, double chance)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            ReceiptLine line = lines[i];
            ReceiptLine? last = way.Lines.LastOrDefault(l => l.Moment <= line.Moment);
            if (things[line].Count() >= needed[i])
                chances[i] += chance;

            if ((last?.HpAfter ?? start.Hp) == ends[i].HpAfter)
                hpChances[i] += chance;

            if ((last?.BlockAfter ?? start.Block) == ends[i].BlockAfter)
                blockChances[i] += chance;
        }
    }

    /// <summary>
    ///     Keeps whatever there is more of in <paramref name="things"/> than the receipt tells.
    /// </summary>
    private void Collect(ILookup<ReceiptLine, ReceiptLine> things, double chance)
    {
        foreach (IGrouping<ReceiptLine, ReceiptLine> thing in things)
        {
            List<ReceiptLine> more = thing.Skip(told[thing.Key].Count()).ToList();
            if (more.Count == 0)
                continue;

            (ReceiptLine? line, double sum, double best) = others.GetValueOrDefault(thing.Key);
            others[thing.Key] = chance > best
                ? (more.Aggregate(Join), sum + chance, chance)
                : (line!, sum + chance, best);
        }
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
