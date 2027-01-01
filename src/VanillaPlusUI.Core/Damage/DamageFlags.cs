using System;

namespace VanillaPlusUI.Core.Damage;

/// <summary>
///     Properties of a hit that change how block and modifiers treat it.
/// </summary>
[Flags]
public enum DamageFlags
{
    /// <summary>An ordinary hit.</summary>
    None = 0,

    /// <summary>
    ///     Block does not absorb the hit, as with Poison.
    /// </summary>
    Unblockable = 1,

    /// <summary>
    ///     Strength and similar damage modifiers do not apply, as with orb damage.
    /// </summary>
    Unpowered = 2,

    /// <summary>
    ///     The hit comes from an attack move, such as a monster's intent.
    /// </summary>
    Move = 4,

    /// <summary>
    ///     The hit comes from the card being previewed, so modifiers that look at the card see it.
    /// </summary>
    Card = 8,
}

/// <summary>
///     What the properties of a hit say together.
/// </summary>
public static class DamageFlagsExtensions
{
    /// <summary>
    ///     Whether the game counts a hit with these <paramref name="flags"/> as an attack.
    /// </summary>
    public static bool IsPoweredAttack(this DamageFlags flags)
    {
        return flags.HasFlag(DamageFlags.Move) && !flags.HasFlag(DamageFlags.Unpowered);
    }
}
