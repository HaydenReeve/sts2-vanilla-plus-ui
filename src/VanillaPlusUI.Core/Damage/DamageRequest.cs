using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Damage;

/// <summary>
///     One hit of damage before any modifier applies.
/// </summary>
/// <param name="Target">The creature the hit is aimed at.</param>
/// <param name="Amount">The hit's base damage.</param>
/// <param name="Dealer">
///     The creature dealing the hit, or <see langword="null"/> for a sourceless hit.
/// </param>
/// <param name="Flags">How block and modifiers treat the hit.</param>
/// <param name="Source">
///     What the display shows as the cause of the HP lost. See <see cref="HpLoss.Source"/>.
/// </param>
public sealed record DamageRequest
(
    CreatureId Target,
    decimal Amount,
    CreatureId? Dealer = null,
    DamageFlags Flags = DamageFlags.None,
    string? Source = null
)
{
    /// <summary>
    ///     Whether the game counts the hit as an attack. See <see cref="HitLanded.IsPoweredAttack"/>.
    /// </summary>
    public bool IsPoweredAttack => Flags.HasFlag(DamageFlags.Move) && !Flags.HasFlag(DamageFlags.Unpowered);
}
