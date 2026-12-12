using System;

namespace CombatForecast.Core.Damage
{
    /// <summary>
    /// Properties of a hit that change how block and modifiers treat it.
    /// </summary>
    [Flags]
    public enum DamageFlags
    {
        /// <summary>An ordinary hit.</summary>
        None = 0,

        /// <summary>Block does not absorb the hit, as with Poison.</summary>
        Unblockable = 1,

        /// <summary>Strength and similar damage modifiers do not apply, as with orb damage.</summary>
        Unpowered = 2,
    }
}
