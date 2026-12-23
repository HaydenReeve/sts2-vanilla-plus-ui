using System.Collections.Generic;
using System.Collections.Immutable;

namespace VanillaPlusUI.Core.Ledgers;

/// <summary>
///     One way a creature can have come to its state, and how likely it is among the ways that lead
///     there.
/// </summary>
/// <param name="HpLosses">
///     The HP each source has cost the creature so far, in the order each source first hit.
/// </param>
/// <param name="BlockArriving">
///     The block gained before the enemies' actions, less any that cleared before them.
/// </param>
/// <param name="DiedBeforeActing">
///     Whether the creature was dead when its turn came in the enemies' actions.
/// </param>
/// <param name="Weight">
///     The chance of this history. The weights of one creature's histories in one branch sum to one.
/// </param>
internal readonly record struct History
    (ImmutableArray<HpLoss> HpLosses, int BlockArriving, bool DiedBeforeActing, double Weight)
{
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
        if (first == second || (first.Length == 1 && second.Length == 1 && first[0].Matches(second[0])))
            return first;

        List<History> merged = new(first.Length + second.Length);
        foreach (History history in first)
            merged.Add(history with { Weight = history.Weight * (1d - share) });

        foreach (History history in second)
        {
            double weight = history.Weight * share;
            int same = merged.FindIndex(history.Matches);
            if (same < 0)
                merged.Add(history with { Weight = weight });
            else
                merged[same] = merged[same] with { Weight = merged[same].Weight + weight };
        }

        return [.. merged];
    }

    private bool Matches(History other)
    {
        return DiedBeforeActing == other.DiedBeforeActing && HasBreakdownOf(other);
    }
}
