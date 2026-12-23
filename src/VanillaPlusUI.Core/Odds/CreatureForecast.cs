using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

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
///     The HP each source costs the creature, in an order the sources can hit in. The amounts sum to
///     the HP lost. This, <paramref name="BlockArriving"/>, and <paramref name="Overkill"/> are the
///     likeliest combination among the outcomes that end at <paramref name="LikeliestHp"/>, so each
///     can be likelier in another combination. It is approximate when many sources hit at random.
/// </param>
/// <param name="BlockArriving">
///     The block the creature gains before the enemies act, in the same combination as
///     <paramref name="HpLosses"/>. It includes block that damage uses up first, and leaves out the
///     block the creature starts with and any that clears before the enemies act. Damage uses up the
///     block the creature starts with first.
/// </param>
/// <param name="Overkill">
///     The damage past zero HP, including hits after the one that kills, in the same combination as
///     <paramref name="HpLosses"/>, so the HP lost plus this is the loss to show for a creature that
///     dies. A <see cref="Kill"/> adds none, and damage a summon passes on counts against its owner
///     only.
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
    int Overkill,
    double DeathBeforeActingChance
)
{
    /// <summary>
    ///     How far apart two equal chances can end up when each is a sum of many fractions.
    /// </summary>
    internal const double ROUNDING = 1e-9;

    /// <summary>
    ///     Whether the creature dies in every outcome.
    /// </summary>
    public bool CertainDeath => DeathChance >= 1d - ROUNDING;

    /// <summary>
    ///     Whether the round can end with more than one HP value.
    /// </summary>
    public bool Uncertain => HpChances.Count > 1;
}
// ReSharper restore NotAccessedPositionalProperty.Global
