using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace VanillaPlusUI.Core.Ledgers
{
    /// <summary>
    /// The state of every creature at one point in the forecast. Every change returns a new ledger.
    /// </summary>
    public sealed class Ledger : IEquatable<Ledger>
    {
        private readonly ImmutableArray<CreatureState> _creatures;

        /// <summary>Creates a ledger holding <paramref name="creatures"/> in combat order.</summary>
        public Ledger(IEnumerable<CreatureState> creatures)
        {
            _creatures = creatures.ToImmutableArray();
        }

        /// <summary>Every creature, in combat order.</summary>
        public IReadOnlyList<CreatureState> Creatures => _creatures;

        /// <summary>Returns the creature with <paramref name="id"/>.</summary>
        public CreatureState this[CreatureId id] => _creatures.First(c => c.Id == id);

        /// <summary>Whether the ledger holds a creature with <paramref name="id"/>.</summary>
        public bool Contains(CreatureId id) => _creatures.Any(c => c.Id == id);

        /// <summary>Returns the living creatures on <paramref name="side"/>, in combat order.</summary>
        public IEnumerable<CreatureState> Alive(Side side) => _creatures.Where(c => c.Side == side && c.IsAlive);

        /// <summary>Returns a ledger with <paramref name="state"/> replacing the creature of the same identifier.</summary>
        public Ledger With(CreatureState state) => new(_creatures.Select(c => c.Id == state.Id ? state : c));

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
