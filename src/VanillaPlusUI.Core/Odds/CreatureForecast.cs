using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Odds;

/// <summary>
///     One creature's HP after the round: its likeliest value, its chance of dying, and every possible
///     value.
/// </summary>
/// <param name="Creature">The creature.</param>
/// <param name="LikeliestHp">
///     Its likeliest HP after the round, the lower value on a tie.
/// </param>
/// <param name="DeathChance">The chance its HP reaches zero.</param>
/// <param name="HpChances">
///     Every possible HP after the round, with its chance.
/// </param>
// Creature is part of the result shape; a later change reads it.
// ReSharper disable NotAccessedPositionalProperty.Global
public sealed record CreatureForecast
    (CreatureId Creature, int LikeliestHp, double DeathChance, IReadOnlyDictionary<int, double> HpChances)
{
    /// <summary>
    ///     Whether the creature dies in every outcome.
    /// </summary>
    public bool CertainDeath => DeathChance >= 1d - 1e-9;

    /// <summary>
    ///     Whether the round can end with more than one HP value.
    /// </summary>
    public bool Uncertain => HpChances.Count > 1;
}
// ReSharper restore NotAccessedPositionalProperty.Global
