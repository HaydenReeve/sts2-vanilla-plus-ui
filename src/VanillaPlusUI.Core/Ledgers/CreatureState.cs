using System;
using System.Collections.Immutable;
using System.Linq;

namespace VanillaPlusUI.Core.Ledgers
{
    /// <summary>
    /// One creature's HP, block, and power amounts at a point in the forecast.
    /// </summary>
    /// <param name="Id">The creature's identifier.</param>
    /// <param name="Side">The side the creature fights on.</param>
    /// <param name="Hp">Current HP.</param>
    /// <param name="MaxHp">Maximum HP, which the display draws the bar against.</param>
    /// <param name="Block">Current block.</param>
    /// <param name="OwnerId">The player that owns this summon, or <see langword="null"/> for a creature with no owner.</param>
    public sealed record CreatureState(CreatureId Id, Side Side, int Hp, int MaxHp, int Block = 0, CreatureId? OwnerId = null)
    {
        /// <summary>Power amounts keyed by the adapter's power identifier, in ordinal order.</summary>
        public ImmutableSortedDictionary<string, int> Powers { get; private init; } =
            ImmutableSortedDictionary<string, int>.Empty.WithComparers(StringComparer.Ordinal);

        /// <summary>Whether the creature has HP left.</summary>
        public bool IsAlive => Hp > 0;

        /// <summary>Returns the amount of a power, or zero when the creature lacks it.</summary>
        public int PowerAmount(string powerId) => Powers.GetValueOrDefault(powerId);

        /// <summary>Returns this creature with a power changed by <paramref name="delta"/>, removed at zero.</summary>
        public CreatureState WithPowerDelta(string powerId, int delta)
        {
            int amount = PowerAmount(powerId) + delta;
            return this with { Powers = amount == 0 ? Powers.Remove(powerId) : Powers.SetItem(powerId, amount) };
        }

        /// <inheritdoc/>
        public bool Equals(CreatureState? other) =>
            other is not null
            && Id == other.Id
            && Side == other.Side
            && Hp == other.Hp
            && MaxHp == other.MaxHp
            && Block == other.Block
            && OwnerId == other.OwnerId
            && HasSamePowers(other);

        /// <summary>Whether <paramref name="other"/> holds exactly the same powers at the same amounts.</summary>
        public bool HasSamePowers(CreatureState other) =>
            Powers.Keys.SequenceEqual(other.Powers.Keys, StringComparer.Ordinal)
            && Powers.Values.SequenceEqual(other.Powers.Values);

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
}
