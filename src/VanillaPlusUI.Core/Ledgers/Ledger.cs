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
    private readonly ImmutableArray<CreatureState> creatures;

    /// <summary>Every creature, in combat order.</summary>
    public IReadOnlyList<CreatureState> Creatures => creatures;

    /// <summary>
    ///     Returns the creature with <paramref name="id"/>.
    /// </summary>
    public CreatureState this[CreatureId id] => creatures.First(c => c.Id == id);

    /// <summary>
    ///     Creates a ledger holding <paramref name="creatures"/> in combat order.
    /// </summary>
    public Ledger(IEnumerable<CreatureState> creatures)
    {
        this.creatures = creatures.ToImmutableArray();
    }

    /// <inheritdoc/>
    public bool Equals(Ledger? other)
    {
        return other is not null && creatures.SequenceEqual(other.creatures);
    }

    /// <summary>
    ///     Whether the ledger holds a creature with <paramref name="id"/>.
    /// </summary>
    public bool Contains(CreatureId id)
    {
        return creatures.Any(c => c.Id == id);
    }

    /// <summary>
    ///     Returns the living creatures on <paramref name="side"/>, in combat order.
    /// </summary>
    public IEnumerable<CreatureState> Alive(Side side)
    {
        return creatures.Where(c => c.Side == side && c.IsAlive);
    }

    /// <summary>
    ///     Returns a ledger with <paramref name="state"/> replacing the creature of the same identifier.
    /// </summary>
    public Ledger With(CreatureState state)
    {
        return new Ledger(creatures.Select(c => c.Id == state.Id ? state : c));
    }

    /// <summary>
    ///     Whether every creature in this ledger has the same breakdown as in <paramref name="other"/>,
    ///     which holds the same creatures.
    /// </summary>
    internal bool HasBreakdownOf(Ledger other)
    {
        for (int i = 0; i < creatures.Length; i++)
        {
            if (!creatures[i].HasBreakdownOf(other.creatures[i]))
                return false;
        }

        return true;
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
        foreach (CreatureState creature in creatures)
            hash.Add(creature);

        return hash.ToHashCode();
    }
}
