using System;
using System.Collections.Immutable;
using System.Linq;

namespace VanillaPlusUI.Core.Ledgers;

/// <summary>What an orb does to HP and block.</summary>
public enum OrbKind
{
    /// <summary>Something nobody can read.</summary>
    Unknown,

    /// <summary>
    ///     Nothing, as with Plasma, which gives energy.
    /// </summary>
    None,

    /// <summary>Lightning hits one enemy at random.</summary>
    HitRandom,

    /// <summary>
    ///     Frost gives its owner block, and gives the other players the same while its owner has
    ///     Hibernate.
    /// </summary>
    Block,

    /// <summary>
    ///     Glass hits every enemy, for one less each time it triggers, and for twice as much when it is
    ///     evoked.
    /// </summary>
    HitAll,

    /// <summary>
    ///     Dark adds its passive to its evoke, which hits the enemy with the least HP.
    /// </summary>
    HitWeakest,
}

/// <summary>One orb a player holds.</summary>
/// <remarks>
///     Orbs are equal when the round can only go on the same way from both, so
///     <paramref name="Model"/> doesn't count.
/// </remarks>
/// <param name="Source">
///     The adapter's identifier for the kind of orb.
/// </param>
/// <param name="Kind">What it does.</param>
/// <param name="Passive">
///     The passive's amount before anything such as Focus.
/// </param>
/// <param name="Evoke">
///     The evoke's amount. It is for a kind that doesn't take it from the passive.
/// </param>
/// <param name="Model">
///     The orb in the adapter's terms. No two orbs in a row share one.
/// </param>
public sealed record Orb(string Source, OrbKind Kind, decimal Passive, decimal Evoke, object Model)
{
    /// <inheritdoc/>
    public bool Equals(Orb? other)
    {
        return other is not null
            && Source == other.Source
            && Kind == other.Kind
            && Passive == other.Passive
            && Evoke == other.Evoke;
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return HashCode.Combine(Source, Passive, Evoke);
    }
}

/// <summary>
///     The orbs a player holds, from the first to be evoked to the last.
/// </summary>
/// <param name="Orbs">The orbs.</param>
/// <param name="Slots">How many there is room for.</param>
/// <param name="OpensSlot">
///     Whether the game adds a slot when the player channels an orb without having one.
/// </param>
public sealed record OrbRow(ImmutableArray<Orb> Orbs, int Slots, bool OpensSlot = false)
{
    /// <summary>
    ///     The most slots the game gives a player.
    /// </summary>
    private const int MOST_SLOTS = 10;

    /// <inheritdoc/>
    public bool Equals(OrbRow? other)
    {
        return ReferenceEquals(this, other)
            || (other is not null
                && Slots == other.Slots
                && OpensSlot == other.OpensSlot
                && Orbs.AsSpan().SequenceEqual(other.Orbs.AsSpan()));
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        return HashCode.Combine(Orbs.Length, Slots);
    }

    /// <summary>
    ///     Returns the orb of <paramref name="model"/> as it is in this row, or <see langword="null"/>
    ///     when it isn't there.
    /// </summary>
    public Orb? Find(object model)
    {
        return Orbs.FirstOrDefault(o => ReferenceEquals(o.Model, model));
    }

    /// <summary>
    ///     Returns this row with <paramref name="orb"/> in place of the one with the same model.
    /// </summary>
    internal OrbRow With(Orb orb)
    {
        return this with { Orbs = [.. Orbs.Select(o => ReferenceEquals(o.Model, orb.Model) ? orb : o)] };
    }

    /// <summary>
    ///     Returns this row without <paramref name="orb"/>.
    /// </summary>
    internal OrbRow Without(Orb orb)
    {
        return this with { Orbs = Orbs.RemoveAll(o => ReferenceEquals(o.Model, orb.Model)) };
    }

    /// <summary>
    ///     Returns this row with <paramref name="amount"/> more slots, or fewer below zero, which takes
    ///     the last orbs away with them.
    /// </summary>
    internal OrbRow WithSlots(int amount)
    {
        int slots = Math.Clamp(Slots + amount, 0, Math.Max(Slots, MOST_SLOTS));
        return this with { Slots = slots, Orbs = [.. Orbs.Take(slots)] };
    }
}
