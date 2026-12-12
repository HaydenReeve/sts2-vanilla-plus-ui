using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace CombatForecast.Core.Ledgers
{
    /// <summary>
    /// The state of every creature at one point in the forecast. Every change returns a new ledger.
    /// </summary>
    public sealed class Ledger : IEquatable<Ledger>
    {
        private readonly ImmutableArray<CreatureState> _creatures;
        private readonly ImmutableDictionary<CreatureId, int> _index;

        /// <summary>Creates a ledger holding <paramref name="creatures"/> in combat order.</summary>
        public Ledger(IEnumerable<CreatureState> creatures)
            : this(creatures.ToImmutableArray())
        {
        }

        private Ledger(ImmutableArray<CreatureState> creatures)
        {
            _creatures = creatures;
            _index = creatures.Select((c, i) => (c.Id, i)).ToImmutableDictionary(p => p.Id, p => p.i);
        }

        private Ledger(ImmutableArray<CreatureState> creatures, ImmutableDictionary<CreatureId, int> index)
        {
            _creatures = creatures;
            _index = index;
        }

        /// <summary>Every creature, in combat order.</summary>
        public IReadOnlyList<CreatureState> Creatures => _creatures;

        /// <summary>Returns the creature with <paramref name="id"/>.</summary>
        public CreatureState this[CreatureId id] => _creatures[_index[id]];

        /// <summary>Returns the living creatures on <paramref name="side"/>, in combat order.</summary>
        public IEnumerable<CreatureState> Alive(Side side) => _creatures.Where(c => c.Side == side && c.IsAlive);

        /// <summary>Returns a ledger with <paramref name="state"/> replacing the creature of the same identifier.</summary>
        public Ledger With(CreatureState state) => new(_creatures.SetItem(_index[state.Id], state), _index);

        /// <inheritdoc/>
        public bool Equals(Ledger? other) => other is not null && _creatures.SequenceEqual(other._creatures);

        /// <inheritdoc/>
        public override bool Equals(object? obj) => Equals(obj as Ledger);

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            HashCode hash = default;
            foreach (CreatureState creature in _creatures)
            {
                hash.Add(creature);
            }

            return hash.ToHashCode();
        }
    }
}
