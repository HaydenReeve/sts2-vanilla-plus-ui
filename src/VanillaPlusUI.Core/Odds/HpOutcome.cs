using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Odds;

/// <summary>
///     One HP a creature can end the round on, its chance, and what leads to it. Every way to end on
///     the same HP counts as one outcome, so a creature has at most one outcome where it dies.
/// </summary>
/// <param name="Hp">The HP after the round.</param>
/// <param name="Chance">The chance of ending on it.</param>
/// <param name="HpLosses">
///     The HP each source costs the creature, in an order the sources can hit in. The amounts sum to
///     the HP lost, and a source that heals has an amount below zero. This and
///     <paramref name="BlockArriving"/> are the likeliest pair among the ways to end on
///     <paramref name="Hp"/>, so either can be likelier with another partner. The pair is approximate
///     when many sources hit at random.
/// </param>
/// <param name="BlockArriving">
///     The block the creature gains before the enemies act, paired with <paramref name="HpLosses"/>.
///     It includes block that damage uses up first, and leaves out the block the creature starts with
///     and any that clears before the enemies act. Damage uses up the block the creature starts with
///     first.
/// </param>
/// <param name="Overkill">
///     The likeliest damage past zero HP when <paramref name="HpLosses"/> and
///     <paramref name="BlockArriving"/> are as given, including hits after the one that kills. A
///     <see cref="Kill"/> adds none, and damage a summon passes on counts against its owner only.
/// </param>
public sealed record HpOutcome
    (int Hp, double Chance, IReadOnlyList<HpLoss> HpLosses, int BlockArriving = 0, int Overkill = 0)
{
    /// <summary>
    ///     How far apart two equal chances can end up when each is a sum of many fractions.
    /// </summary>
    internal const double ROUNDING = 1e-9;

    /// <summary>Whether the creature dies.</summary>
    public bool Dies => Hp == 0;

    /// <summary>Whether nothing else can happen.</summary>
    public bool Certain => IsCertain(Chance);

    /// <summary>
    ///     The loss to show: the HP lost, plus any damage past zero, so a player who dies sees how much
    ///     more block they need.
    /// </summary>
    public int Loss => HpLosses.Sum(l => l.Amount) + Overkill;

    /// <summary>
    ///     The chance to show, as a whole percentage that reads 0% or 100% only when it is exactly that.
    /// </summary>
    public string Odds => Chance switch
    {
        <= 0d => "0%",
        < 0.01 => "<1%",
        _ when IsCertain(Chance) => "100%",
        > 0.99 => ">99%",
        _ => $"{Chance * 100d:0}%",
    };

    internal static bool IsCertain(double chance)
    {
        return chance >= 1d - ROUNDING;
    }
}
