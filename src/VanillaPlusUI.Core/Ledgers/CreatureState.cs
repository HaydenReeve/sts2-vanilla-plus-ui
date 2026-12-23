using System;
using System.Collections.Immutable;

namespace VanillaPlusUI.Core.Ledgers;

/// <summary>
///     One creature's HP, block, and power amounts at a point in the forecast, and the ways it can
///     have come to them.
/// </summary>
/// <remarks>
///     Two states are equal when the round can only go on the same way from both, so
///     <see cref="Histories"/> don't count towards equality.
/// </remarks>
/// <param name="Id">The creature's identifier.</param>
/// <param name="Side">The side the creature fights on.</param>
/// <param name="Hp">Current HP.</param>
/// <param name="MaxHp">
///     Maximum HP, which the display draws the bar against.
/// </param>
/// <param name="Block">Current block.</param>
/// <param name="OwnerId">
///     The player that owns this summon, or <see langword="null"/> for a creature with no owner.
/// </param>
public sealed record CreatureState
    (CreatureId Id, Side Side, int Hp, int MaxHp, int Block = 0, CreatureId? OwnerId = null)
{
    private static readonly ImmutableArray<History> untouched = [new([], 0, false, 1d)];

    /// <summary>
    ///     Power amounts keyed by the adapter's power identifier, in ordinal order.
    /// </summary>
    public ImmutableSortedDictionary<string, int> Powers { get; private init; }
        = ImmutableSortedDictionary<string, int>.Empty.WithComparers(StringComparer.Ordinal);

    /// <summary>
    ///     Every way the creature can have come to this state.
    /// </summary>
    internal ImmutableArray<History> Histories { get; init; } = untouched;

    /// <summary>Whether the creature has HP left.</summary>
    public bool IsAlive => Hp > 0;

    /// <inheritdoc/>
    public bool Equals(CreatureState? other)
    {
        if (ReferenceEquals(this, other))
            return true;

        return other is not null
            && Id == other.Id
            && Side == other.Side
            && Hp == other.Hp
            && MaxHp == other.MaxHp
            && Block == other.Block
            && OwnerId == other.OwnerId
            && HasPowersOf(other);
    }

    /// <summary>
    ///     Returns the amount of a power, or zero when the creature lacks it.
    /// </summary>
    public int PowerAmount(string powerId)
    {
        return Powers.GetValueOrDefault(powerId);
    }

    /// <summary>
    ///     Returns this creature with a power changed by <paramref name="delta"/>, removed at zero.
    /// </summary>
    public CreatureState WithPowerDelta(string powerId, int delta)
    {
        int amount = PowerAmount(powerId) + delta;
        return this with { Powers = amount == 0 ? Powers.Remove(powerId) : Powers.SetItem(powerId, amount) };
    }

    /// <summary>
    ///     Returns this creature with <paramref name="amount"/> HP lost to <paramref name="source"/>.
    /// </summary>
    internal CreatureState WithHpLost(int amount, string? source)
    {
        return this with
        {
            Hp = Hp - amount,
            Histories = ImmutableArray.CreateRange(
                Histories,
                static (history, loss) => history.WithHpLost(loss.amount, loss.source),
                (amount, source)
            ),
        };
    }

    /// <summary>
    ///     Returns this creature with <paramref name="change"/> applied to each of its histories.
    /// </summary>
    internal CreatureState WithHistories(Func<History, History> change)
    {
        return this with { Histories = ImmutableArray.CreateRange(Histories, change) };
    }

    // Merging compares powers often, so this avoids the allocations LINQ would make.
    private bool HasPowersOf(CreatureState other)
    {
        if (ReferenceEquals(Powers, other.Powers))
            return true;

        if (Powers.Count != other.Powers.Count)
            return false;

        foreach ((string key, int value) in Powers)
        {
            if (other.PowerAmount(key) != value)
                return false;
        }

        return true;
    }

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.Add(Id);
        hash.Add(Hp);
        hash.Add(Block);

        foreach ((string key, int value) in Powers)
        {
            hash.Add(key, StringComparer.Ordinal);
            hash.Add(value);
        }

        return hash.ToHashCode();
    }
}
