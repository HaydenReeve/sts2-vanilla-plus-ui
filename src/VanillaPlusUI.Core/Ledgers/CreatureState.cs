using System;
using System.Collections.Immutable;
using System.Linq;

namespace VanillaPlusUI.Core.Ledgers;

/// <summary>
///     One creature's HP, block, and power amounts at a point in the forecast, and how it came to
///     them.
/// </summary>
/// <remarks>
///     Two states are equal when the round can only go on the same way from both, so
///     <see cref="HpLosses"/> and <see cref="BlockArriving"/> don't count towards equality.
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
    /// <summary>
    ///     Power amounts keyed by the adapter's power identifier, in ordinal order.
    /// </summary>
    public ImmutableSortedDictionary<string, int> Powers { get; private init; }
        = ImmutableSortedDictionary<string, int>.Empty.WithComparers(StringComparer.Ordinal);

    /// <summary>
    ///     The HP each source has cost the creature so far, in the order each source first hit.
    /// </summary>
    public ImmutableArray<HpLoss> HpLosses { get; private init; } = [];

    /// <summary>
    ///     The block the creature has gained so far, up to the enemies' actions.
    /// </summary>
    public int BlockArriving { get; internal init; }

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
            && (ReferenceEquals(Powers, other.Powers)
                || (Powers.Count == other.Powers.Count && Powers.All(p => other.PowerAmount(p.Key) == p.Value)));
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
        int position = HpLosses.Length - 1;
        while (position >= 0 && HpLosses[position].Source != source)
            position--;

        return this with
        {
            Hp = Hp - amount,
            HpLosses = position < 0
                ? HpLosses.Add(new HpLoss(source, amount))
                : HpLosses.SetItem(position, new HpLoss(source, HpLosses[position].Amount + amount)),
        };
    }

    /// <summary>
    ///     Whether <paramref name="other"/> lost its HP to the same sources and has the same block
    ///     arriving.
    /// </summary>
    internal bool HasBreakdownOf(CreatureState other)
    {
        return BlockArriving == other.BlockArriving && HpLosses.SequenceEqual(other.HpLosses);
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
