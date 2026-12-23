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
/// <param name="Weight">
///     The chance of this history. The weights of one creature's histories in one branch sum to one,
///     less the histories dropped to stay within <see cref="MOST"/>.
/// </param>
internal readonly record struct History(ImmutableArray<HpLoss> HpLosses, int BlockArriving, double Weight)
{
    /// <summary>
    ///     How many histories one creature keeps in one branch. Past it, a merge drops the least likely,
    ///     so the likeliest breakdown is approximate, but it still sums to the HP lost.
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
    ///     source, in any order, and the same block arriving.
    /// </summary>
    public bool HasBreakdownOf(History other)
    {
        if (BlockArriving != other.BlockArriving || HpLosses.Length != other.HpLosses.Length)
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
        foreach (History history in first)
            Add(merged, history, 1d - share);

        foreach (History history in second)
            Add(merged, history, share);

        if (merged.Count > MOST)
        {
            merged.Sort((a, b) => b.Weight.CompareTo(a.Weight));
            merged.RemoveRange(MOST, merged.Count - MOST);
        }

        return [.. merged];
    }

    /// <summary>
    ///     Adds <paramref name="history"/> to <paramref name="histories"/> with its weight scaled by
    ///     <paramref name="share"/>, joined to the entry that shows the same breakdown when there is one.
    /// </summary>
    public static void Add(List<History> histories, History history, double share)
    {
        double weight = history.Weight * share;
        int same = histories.FindIndex(history.HasBreakdownOf);
        if (same < 0)
            histories.Add(history with { Weight = weight });
        else
            histories[same] = histories[same] with { Weight = histories[same].Weight + weight };
    }
}
