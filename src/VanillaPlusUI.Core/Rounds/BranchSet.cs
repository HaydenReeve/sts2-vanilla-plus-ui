using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     Collects branches and merges those whose ledgers are equal, so the forecast never replays the
///     same state twice.
/// </summary>
/// <remarks>
///     Equal ledgers can have reached their state in different ways. A merged branch keeps the
///     breakdown that carries the most probability among the branches that merged into it, and the
///     first of them on a tie.
/// </remarks>
internal sealed class BranchSet
{
    private readonly List<Branch> branches = new();

    /// <summary>
    ///     Each breakdown seen for a merged branch, by the branch's position. A position is absent while
    ///     every branch merged there shares one breakdown.
    /// </summary>
    private Dictionary<int, List<Branch>>? breakdowns;

    /// <summary>
    ///     Where each ledger sits in the set, or <see langword="null"/> until a second branch arrives,
    ///     because most sets only ever hold one.
    /// </summary>
    private Dictionary<Ledger, int>? positions;

    public BranchSet(IEnumerable<Branch> branches)
    {
        foreach (Branch branch in branches)
            Add(branch);
    }

    public void Add(Branch branch)
    {
        if (branches.Count == 0)
        {
            branches.Add(branch);
            return;
        }

        positions ??= new Dictionary<Ledger, int> { [branches[0].Ledger] = 0 };

        if (positions.TryAdd(branch.Ledger, branches.Count))
        {
            branches.Add(branch);
            return;
        }

        int position = positions[branch.Ledger];
        Branch merged = branches[position];
        branches[position] = merged.Plus(branch);

        if (breakdowns is null || !breakdowns.TryGetValue(position, out List<Branch>? seen))
        {
            if (merged.Ledger.HasBreakdownOf(branch.Ledger))
                return;

            breakdowns ??= new Dictionary<int, List<Branch>>();
            breakdowns[position] = seen = [merged];
        }

        int same = seen.FindIndex(b => b.Ledger.HasBreakdownOf(branch.Ledger));
        if (same < 0)
            seen.Add(branch);
        else
            seen[same] = seen[same].Plus(branch);
    }

    /// <summary>
    ///     Returns the merged branches, in the order their ledgers first appeared.
    /// </summary>
    public List<Branch> Merged()
    {
        if (breakdowns is null)
            return branches;

        foreach ((int position, List<Branch> seen) in breakdowns)
            branches[position] = branches[position] with { Ledger = seen.MaxBy(b => b.Probability)!.Ledger };

        return branches;
    }
}
