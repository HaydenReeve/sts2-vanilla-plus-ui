using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;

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
///     How much more HP the creature needed at the worst point of the round, had it stood through all
///     of it, in the likeliest case when <paramref name="HpLosses"/> and
///     <paramref name="BlockArriving"/> are as given. With that much more it still dies, and with one
///     more it lives. For a player it counts everything that would still have come, such as Poison
///     after an attack that kills. Block that gets in the way of it does as well as HP, and nothing
///     gets in the way of Poison. A death that no HP prevents adds none, and damage a summon passes on
///     counts against its owner only.
/// </param>
public sealed record HpOutcome
    (int Hp, double Chance, IReadOnlyList<HpLoss> HpLosses, int BlockArriving = 0, int Overkill = 0)
{
    /// <summary>
    ///     How far apart two equal chances can end up when each is a sum of many fractions.
    /// </summary>
    internal const double ROUNDING = 1e-9;

    /// <summary>
    ///     The attack damage that got past the creature's block after its HP ran out.
    /// </summary>
    public int AttackOverkill { get; init; }

    /// <summary>Whether the creature dies.</summary>
    public bool Dies => Hp == 0;

    /// <summary>Whether nothing else can happen.</summary>
    public bool Certain => IsCertain(Chance);

    /// <summary>
    ///     The loss to show: the HP lost, plus the <see cref="Overkill"/>, so a player who dies sees how
    ///     much more they need.
    /// </summary>
    public int Loss => HpLosses.Sum(l => l.Amount) + Overkill;

    /// <inheritdoc cref="OddsOf"/>
    public string Odds => OddsOf(Chance);

    /// <summary>
    ///     The chance to show, as a whole percentage that reads 0% or 100% only when it is exactly that.
    /// </summary>
    public static string OddsOf(double chance)
    {
        return chance switch
        {
            <= 0d => "0%",
            < 0.01 => "<1%",
            _ when IsCertain(chance) => "100%",
            > 0.99 => ">99%",
            _ => $"{chance * 100d:0}%",
        };
    }

    internal static bool IsCertain(double chance)
    {
        return chance >= 1d - ROUNDING;
    }
}
