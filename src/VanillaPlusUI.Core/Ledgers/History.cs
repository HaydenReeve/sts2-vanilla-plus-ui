using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace VanillaPlusUI.Core.Ledgers;

/// <summary>
///     One breakdown of how a creature can have come to its state, and how likely it is among the ways
///     that lead there.
/// </summary>
/// <param name="HpLosses">
///     The HP each source has cost the creature so far, in the order each source first hit.
/// </param>
/// <param name="BlockArriving">
///     The block gained before the enemies' actions, less any that cleared before them.
/// </param>
/// <param name="Aftermath">
///     What the creature would have been through since it died, had it stood.
/// </param>
/// <param name="Weight">
///     The chance of this history. The weights of one creature's histories in one branch sum to one,
///     less the histories dropped to stay within <see cref="MOST"/>.
/// </param>
internal readonly record struct History(
    ImmutableArray<HpLoss> HpLosses,
    int BlockArriving,
    Aftermath Aftermath,
    double Weight
)
{
    /// <summary>
    ///     How many histories one creature carries from one effect, or one reader, to the next. Past it,
    ///     the least likely are dropped, so the likeliest breakdown is approximate, but it still sums to
    ///     the HP lost.
    /// </summary>
    public const int MOST = 16;

    /// <summary>
    ///     Returns this history with <paramref name="amount"/> more HP lost to <paramref name="source"/>.
    /// </summary>
    public History WithHpLost(int amount, string? source)
    {
        int position = HpLosses.Length - 1;
        while (position >= 0 && HpLosses[position].Source != source)
            position--;

        return this with
        {
            HpLosses = position < 0
                ? HpLosses.Add(new HpLoss(source, amount))
                : HpLosses.SetItem(position, new HpLoss(source, HpLosses[position].Amount + amount)),
        };
    }

    /// <summary>
    ///     Returns this history with <paramref name="amount"/> block cleared. Damage uses up the block the
    ///     creature starts with first, so the block left to clear arrived last.
    /// </summary>
    public History WithBlockCleared(int amount)
    {
        return this with { BlockArriving = Math.Max(0, BlockArriving - amount) };
    }

    /// <summary>
    ///     Whether <paramref name="other"/> shows the player the same breakdown: the same HP lost to each
    ///     source, in any order, the same block arriving, and the same aftermath.
    /// </summary>
    public bool HasBreakdownOf(History other)
    {
        if (BlockArriving != other.BlockArriving
            || Aftermath != other.Aftermath
            || HpLosses.Length != other.HpLosses.Length)
            return false;

        foreach (HpLoss loss in HpLosses)
        {
            if (!other.HpLosses.Contains(loss))
                return false;
        }

        return true;
    }

    /// <summary>
    ///     Returns the histories of two merged branches, where <paramref name="share"/> of the merged
    ///     chance comes from <paramref name="second"/>.
    /// </summary>
    public static ImmutableArray<History> Merge(
        ImmutableArray<History> first,
        ImmutableArray<History> second,
        double share
    )
    {
        // Most merged branches differ in other creatures only, and share this one's single history.
        if (first == second || (first.Length == 1 && second.Length == 1 && first[0].HasBreakdownOf(second[0])))
            return first;

        List<History> merged = new(first.Length + second.Length);

        // The first branch's histories differ from each other, so only the second's need a match. Clearing
        // block can leave two alike, and the tally joins those.
        foreach (History history in first)
            merged.Add(history with { Weight = history.Weight * (1d - share) });

        foreach (History history in second)
            Add(merged, history, share);

        return [.. merged];
    }

    /// <summary>
    ///     Adds <paramref name="history"/> to <paramref name="histories"/> with its weight scaled by
    ///     <paramref name="share"/>, joined to the entry that shows the same breakdown when there is one.
    /// </summary>
    public static void Add(List<History> histories, History history, double share)
    {
        double weight = history.Weight * share;

        for (int i = 0; i < histories.Count; i++)
        {
            if (!history.HasBreakdownOf(histories[i]))
                continue;

            histories[i] = histories[i] with { Weight = histories[i].Weight + weight };
            return;
        }

        histories.Add(history with { Weight = weight });
    }
}
