using System.Collections.Generic;
using System.Linq;

namespace VanillaPlusUI.Core.Odds;

/// <summary>
///     What the round does to one creature, in the terms the display shows. It holds no game types, so
///     the display draws a forecast and a description written by hand the same way.
/// </summary>
/// <param name="Outcomes">
///     Every HP the creature can end on, likeliest first, the lower HP first on a tie for likeliest.
/// </param>
/// <param name="DeathBeforeActingChance">
///     The chance the creature is dead by the time an enemy in its place would act, after every enemy
///     ahead of it has acted.
/// </param>
public sealed record CreatureForecast(IReadOnlyList<HpOutcome> Outcomes, double DeathBeforeActingChance = 0d)
{
    /// <summary>
    ///     The source in <see cref="NotPreviewed"/> when the whole forecast failed.
    /// </summary>
    public const string EVERYTHING = "EVERYTHING";

    /// <summary>
    ///     The game's model identifiers of the powers and relics that do something this round that the
    ///     forecast can't work out, or <see cref="EVERYTHING"/>.
    /// </summary>
    public IReadOnlyList<string> NotPreviewed { get; init; } = [];

    /// <summary>
    ///     The outcome to show when only one fits.
    /// </summary>
    public HpOutcome Likeliest => Outcomes[0];

    /// <summary>
    ///     The most HP the creature can end on. The HP above it is lost for certain.
    /// </summary>
    public int BestHp => Outcomes.Max(o => o.Hp);

    /// <summary>
    ///     The least HP the creature can end on. The HP between it and <see cref="BestHp"/> depends on
    ///     chance.
    /// </summary>
    public int WorstHp => Outcomes.Min(o => o.Hp);

    /// <summary>
    ///     The outcome where the creature dies, or <see langword="null"/> when it always survives.
    /// </summary>
    public HpOutcome? Death => Outcomes.FirstOrDefault(o => o.Dies);

    /// <summary>
    ///     Whether the creature certainly dies before it can act, so its intent never happens.
    /// </summary>
    public bool NeverActs => HpOutcome.IsCertain(DeathBeforeActingChance);
}
