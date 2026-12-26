using System.Collections.Generic;
using System.Runtime.InteropServices;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     Collects branches and merges those whose ledgers are equal, so the forecast never replays the
///     same state twice.
/// </summary>
internal sealed class BranchSet
{
    /// <summary>
    ///     Where each ledger sits in the set, or <see langword="null"/> until a second branch arrives,
    ///     because most sets only ever hold one.
    /// </summary>
    private Dictionary<Ledger, int>? positions;

    /// <summary>
    ///     The merged branches, in the order their ledgers first appeared.
    /// </summary>
    public List<Branch> Branches { get; } = new();

    /// <summary>
    ///     Adds <paramref name="branch"/>, or merges it into one with an equal ledger.
    /// </summary>
    public void Add(Branch branch)
    {
        if (Branches.Count == 0)
        {
            Branches.Add(branch);
            return;
        }

        positions ??= new Dictionary<Ledger, int> { [Branches[0].Ledger] = 0 };

        // One lookup finds the place or makes it, because hashing a ledger walks every power.
        ref int position = ref CollectionsMarshal.GetValueRefOrAddDefault(positions, branch.Ledger, out bool seen);

        if (seen)
        {
            Branches[position] = Branches[position].MergedWith(branch);
            return;
        }

        position = Branches.Count;
        Branches.Add(branch);
    }
}
