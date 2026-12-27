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
    ///     What brought another enemy into the fight since the forecast began, if anything has. The ledger
    ///     doesn't hold that enemy, which a random effect can still pick.
    /// </summary>
    public string? JoinedBy { get; }

    /// <summary>
    ///     Returns the creature with <paramref name="id"/>.
    /// </summary>
    public CreatureState this[CreatureId id] => Creatures[PositionOf(id)];

    /// <summary>
    ///     Creates a ledger holding <paramref name="creatures"/> in combat order.
    /// </summary>
    public Ledger(IEnumerable<CreatureState> creatures) : this(creatures.ToImmutableArray()) { }

    private Ledger(ImmutableArray<CreatureState> creatures, string? joinedBy = null)
    {
        Creatures = creatures;
        JoinedBy = joinedBy;
    }

    /// <inheritdoc/>
    public bool Equals(Ledger? other)
    {
        return other is not null && JoinedBy == other.JoinedBy && Creatures.SequenceEqual(other.Creatures);
    }

    /// <summary>
    ///     Whether the ledger holds a creature with <paramref name="id"/>.
    /// </summary>
    public bool Contains(CreatureId id)
    {
        return Find(id) >= 0;
    }

    /// <summary>
    ///     Returns the living creatures on <paramref name="side"/>, in combat order.
    /// </summary>
    public IEnumerable<CreatureState> Alive(Side side)
    {
        return Creatures.Where(c => c.Side == side && c.IsAlive);
    }

    /// <summary>
    ///     Whether any creature on <paramref name="side"/> lives. Every step asks this, so it doesn't
    ///     allocate.
    /// </summary>
    public bool HasAlive(Side side)
    {
        foreach (CreatureState creature in Creatures)
        {
            if (creature.Side == side && creature.IsAlive)
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Returns a ledger with <paramref name="state"/> replacing the creature of the same identifier.
    /// </summary>
    public Ledger With(CreatureState state)
    {
        return new Ledger(Creatures.SetItem(PositionOf(state.Id), state), JoinedBy);
    }

    /// <summary>
    ///     Returns this ledger with a dead creature back on its feet at <paramref name="hp"/>, along with
    ///     the summons that went with it.
    /// </summary>
    internal Ledger WithStanding(CreatureId id, int hp)
    {
        return new Ledger(
            [
                .. Creatures.Select(c => c.Id == id ? c with { Hp = hp } :
                    c.OwnerId == id && !c.IsAlive && c.HpHadItStood > 0 ? c with { Hp = c.HpHadItStood } : c
                ),
            ],
            JoinedBy
        );
    }

    /// <summary>
    ///     Returns this ledger as a new step begins. The powers in <see cref="CreatureState.Removed"/> don't
    ///     act any more.
    /// </summary>
    internal Ledger WithoutRemoved()
    {
        Ledger cleared = this;

        foreach (CreatureState creature in Creatures)
        {
            if (creature.Removed.Count > 0)
                cleared = cleared.With(creature with { Removed = creature.Removed.Clear() });
        }

        return cleared;
    }

    /// <summary>
    ///     Returns this ledger with <see cref="JoinedBy"/> set to <paramref name="source"/>.
    /// </summary>
    internal Ledger WithJoined(string source)
    {
        return new Ledger(Creatures, source);
    }

    /// <summary>
    ///     Returns this ledger with the past of <paramref name="other"/>, an equal ledger, merged into its
    ///     own. <paramref name="share"/> is the part of the merged chance that comes from
    ///     <paramref name="other"/>.
    /// </summary>
    internal Ledger MergedWith(Ledger other, double share)
    {
        ImmutableArray<CreatureState> merged = Creatures;

        for (int i = 0; i < Creatures.Length; i++)
        {
            CreatureState creature = Creatures[i].MergedWith(other.Creatures[i], share);
            if (!ReferenceEquals(creature, Creatures[i]))
                merged = merged.SetItem(i, creature);
        }

        return merged == Creatures ? this : new Ledger(merged, JoinedBy);
    }

    /// <summary>
    ///     Returns this ledger with only the likeliest histories of each creature, up to
    ///     <see cref="History.MOST"/>.
    /// </summary>
    internal Ledger WithLikeliestHistories()
    {
        Ledger trimmed = this;

        foreach (CreatureState creature in Creatures)
        {
            if (creature.Histories.Length <= History.MOST)
                continue;

            IEnumerable<History> likeliest = creature.Histories.OrderByDescending(h => h.Weight).Take(History.MOST);
            trimmed = trimmed.With(creature with { Histories = [.. likeliest] });
        }

        return trimmed;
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
        int position = Find(id);
        return position >= 0 ? position : throw new KeyNotFoundException($"The ledger holds no creature {id.Value}.");
    }

    /// <summary>
    ///     Returns where the creature with <paramref name="id"/> is, or -1 when the ledger doesn't hold
    ///     it.
    /// </summary>
    private int Find(CreatureId id)
    {
        for (int i = 0; i < Creatures.Length; i++)
        {
            if (Creatures[i].Id == id)
                return i;
        }

        return -1;
    }
}
