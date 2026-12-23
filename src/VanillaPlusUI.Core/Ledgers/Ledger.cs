using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace VanillaPlusUI.Core.Ledgers;

/// <summary>
///     The state of every creature at one point in the forecast. Every change returns a new ledger.
/// </summary>
public sealed class Ledger : IEquatable<Ledger>
{
    /// <summary>Every creature, in combat order.</summary>
    public ImmutableArray<CreatureState> Creatures { get; }

    /// <summary>
    ///     Returns the creature with <paramref name="id"/>.
    /// </summary>
    public CreatureState this[CreatureId id] => Creatures[PositionOf(id)];

    /// <summary>
    ///     Creates a ledger holding <paramref name="creatures"/> in combat order.
    /// </summary>
    public Ledger(IEnumerable<CreatureState> creatures) : this(creatures.ToImmutableArray()) { }

    private Ledger(ImmutableArray<CreatureState> creatures)
    {
        Creatures = creatures;
    }

    /// <inheritdoc/>
    public bool Equals(Ledger? other)
    {
        return other is not null && Creatures.SequenceEqual(other.Creatures);
    }

    /// <summary>
    ///     Whether the ledger holds a creature with <paramref name="id"/>.
    /// </summary>
    public bool Contains(CreatureId id)
    {
        return Creatures.Any(c => c.Id == id);
    }

    /// <summary>
    ///     Returns the living creatures on <paramref name="side"/>, in combat order.
    /// </summary>
    public IEnumerable<CreatureState> Alive(Side side)
    {
        return Creatures.Where(c => c.Side == side && c.IsAlive);
    }

    /// <summary>
    ///     Returns a ledger with <paramref name="state"/> replacing the creature of the same identifier.
    /// </summary>
    public Ledger With(CreatureState state)
    {
        return new Ledger(Creatures.SetItem(PositionOf(state.Id), state));
    }

    /// <summary>
    ///     Returns this ledger with the histories of <paramref name="other"/>, an equal ledger, merged
    ///     into its own. <paramref name="share"/> is the part of the merged chance that comes from
    ///     <paramref name="other"/>.
    /// </summary>
    internal Ledger MergedWith(Ledger other, double share)
    {
        ImmutableArray<CreatureState> merged = Creatures;

        for (int i = 0; i < Creatures.Length; i++)
        {
            ImmutableArray<History> own = Creatures[i].Histories;
            ImmutableArray<History> histories = History.Merge(own, other.Creatures[i].Histories, share);
            if (histories != own)
                merged = merged.SetItem(i, Creatures[i] with { Histories = histories });
        }

        return merged == Creatures ? this : new Ledger(merged);
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj)
    {
        return Equals(obj as Ledger);
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        foreach (CreatureState creature in Creatures)
            hash.Add(creature);

        return hash.ToHashCode();
    }

    private int PositionOf(CreatureId id)
    {
        for (int i = 0; i < Creatures.Length; i++)
        {
            if (Creatures[i].Id == id)
                return i;
        }

        throw new KeyNotFoundException($"The ledger holds no creature {id.Value}.");
    }
}
