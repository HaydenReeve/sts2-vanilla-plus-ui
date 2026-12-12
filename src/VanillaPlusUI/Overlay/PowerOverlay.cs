using System;
using System.Collections.Generic;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;

namespace VanillaPlusUI.Overlay
{
    /// <summary>
    /// Hands the game's hooks a creature's powers as the forecast has them, during a forecast hook call only.
    /// The patched game methods call <see cref="PowersFor"/> and <see cref="ListFor"/>; with no frame active,
    /// both return the creature's own list, so the game behaves exactly as unpatched.
    /// </summary>
    internal static class PowerOverlay
    {
        private static readonly AccessTools.FieldRef<Creature, List<PowerModel>> LivePowers =
            AccessTools.FieldRefAccess<Creature, List<PowerModel>>("_powers");

        [ThreadStatic]
        private static OverlayFrame? _active;

        /// <summary>Whether the patches applied and the self-test passed, so forecasts may enter frames.</summary>
        public static bool Enabled { get; set; }

        /// <summary>Replaces the game's read of <c>Creature.Powers</c> in its hook listener iterator.</summary>
        public static IReadOnlyList<PowerModel> PowersFor(Creature creature) => _active?.PowersOf(creature) ?? LivePowers(creature);

        /// <summary>Replaces the game's read of <c>Creature._powers</c> in its power lookups.</summary>
        public static List<PowerModel> ListFor(Creature creature) => _active?.PowersOf(creature) ?? LivePowers(creature);

        /// <summary>Makes <paramref name="frame"/> active until the returned scope is disposed, restoring the previous one.</summary>
        public static Scope Enter(OverlayFrame frame)
        {
            OverlayFrame? previous = _active;
            _active = Enabled ? frame : previous;
            return new Scope(previous);
        }

        /// <summary>Restores the frame that was active before <see cref="Enter"/>.</summary>
        internal readonly struct Scope : IDisposable
        {
            private readonly OverlayFrame? _previous;

            public Scope(OverlayFrame? previous)
            {
                _previous = previous;
            }

            public void Dispose() => _active = _previous;
        }
    }
}
