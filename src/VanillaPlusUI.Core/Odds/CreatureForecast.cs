using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Odds;

/// <summary>
///     One creature's HP after the round: its likeliest value, what leads to it, its chance of dying,
///     and every possible value.
/// </summary>
/// <param name="Creature">The creature.</param>
/// <param name="LikeliestHp">
///     Its likeliest HP after the round, the lower value on a tie.
/// </param>
/// <param name="DeathChance">The chance its HP reaches zero.</param>
/// <param name="HpChances">
///     Every possible HP after the round, with its chance.
/// </param>
/// <param name="HpLosses">
///     The HP each source costs the creature in the likeliest outcome that ends at
///     <paramref name="LikeliestHp"/>, in the order each source first hits. The amounts sum to the HP
///     the creature loses.
/// </param>
/// <param name="BlockArriving">
///     The block the creature gains before the enemies act, in the same outcome as
///     <paramref name="HpLosses"/>. It leaves out the block the creature starts with.
/// </param>
/// <param name="DeathBeforeActingChance">
///     The chance the creature is dead by the time an enemy in its place would act, after every enemy
///     ahead of it has acted.
/// </param>
// Creature is part of the result shape; a later change reads it.
// ReSharper disable NotAccessedPositionalProperty.Global
public sealed record CreatureForecast
(
    CreatureId Creature,
    int LikeliestHp,
    double DeathChance,
    IReadOnlyDictionary<int, double> HpChances,
    IReadOnlyList<HpLoss> HpLosses,
    int BlockArriving,
    double DeathBeforeActingChance
)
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
