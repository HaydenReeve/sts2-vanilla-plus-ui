using System;
using System.Collections.Immutable;
using System.Linq;

namespace CombatForecast.Core.Ledgers
{
    /// <summary>
    /// One creature's HP, block, and power amounts at a point in the forecast.
    /// </summary>
    public sealed record CreatureState
    {
        /// <summary>Creates a creature with no powers.</summary>
        public CreatureState(CreatureId id, Side side, int hp, int maxHp, int block = 0, CreatureId? ownerId = null)
        {
            Id = id;
            Side = side;
            Hp = hp;
            MaxHp = maxHp;
            Block = block;
            OwnerId = ownerId;
        }

        /// <summary>The creature's identifier.</summary>
        public CreatureId Id { get; init; }

        /// <summary>The side the creature fights on.</summary>
        public Side Side { get; init; }

        /// <summary>Current HP.</summary>
        public int Hp { get; init; }

        /// <summary>Maximum HP.</summary>
        public int MaxHp { get; init; }

        /// <summary>Current block.</summary>
        public int Block { get; init; }

        /// <summary>The player that owns this summon, or <see langword="null"/> for a creature with no owner.</summary>
        public CreatureId? OwnerId { get; init; }

        /// <summary>Power amounts keyed by the adapter's power identifier.</summary>
        public ImmutableSortedDictionary<string, int> Powers { get; init; } = ImmutableSortedDictionary<string, int>.Empty.WithComparers(StringComparer.Ordinal);

        /// <summary>Whether the creature has HP left.</summary>
        public bool IsAlive => Hp > 0;

        /// <summary>Returns the amount of a power, or zero when the creature lacks it.</summary>
        public int PowerAmount(string powerId) => Powers.TryGetValue(powerId, out int amount) ? amount : 0;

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
            && Powers.Count == other.Powers.Count
            && Powers.All(p => other.Powers.TryGetValue(p.Key, out int amount) && amount == p.Value);

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            HashCode hash = default;
            hash.Add(Id);
            hash.Add(Hp);
            hash.Add(Block);
            foreach (var power in Powers)
            {
                hash.Add(power.Key, StringComparer.Ordinal);
                hash.Add(power.Value);
            }

            return hash.ToHashCode();
        }
    }
}
