using CombatForecast.Core.Ledgers;

namespace CombatForecast.Core.Damage
{
    /// <summary>
    /// One hit of damage before any modifier applies.
    /// </summary>
    /// <param name="Target">The creature the hit is aimed at.</param>
    /// <param name="Amount">The hit's base damage.</param>
    /// <param name="Dealer">The creature dealing the hit, or <see langword="null"/> for a sourceless hit.</param>
    /// <param name="Flags">How block and modifiers treat the hit.</param>
    public sealed record DamageRequest(CreatureId Target, decimal Amount, CreatureId? Dealer = null, DamageFlags Flags = DamageFlags.None);
}
