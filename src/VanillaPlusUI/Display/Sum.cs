using System.Collections.Generic;

namespace VanillaPlusUI.Display;

/// <summary>One number before a line's equals sign.</summary>
/// <param name="Amount">
///     What it adds to block and HP: above zero for block and healing, and below zero for damage.
/// </param>
/// <param name="Cards">
///     How many cards in the hand it counts, or 0 when it doesn't count them.
/// </param>
internal readonly record struct SumTerm(int Amount, int Cards);

/// <summary>
///     What a round adds to a creature's block and HP, as the line beside its bar writes it. What
///     counts the cards in your hand stands apart, because playing one changes it.
/// </summary>
/// <param name="FromHand">
///     Block that counts the cards in the hand, as from Cloak Clasp.
/// </param>
/// <param name="ToHand">Damage that counts them, as from Regret.</param>
/// <param name="Gain">All other block and healing.</param>
/// <param name="Damage">All other damage, before block.</param>
internal readonly record struct Sum(SumTerm FromHand, SumTerm ToHand, SumTerm Gain, SumTerm Damage)
{
    /// <summary>
    ///     Whether it is one number or none, so that it says the same as what comes after the equals sign
    ///     when there is no block before it.
    /// </summary>
    public bool IsOneNumber => FromHand.Cards + ToHand.Cards == 0 && (Gain.Amount == 0 || Damage.Amount == 0);

    /// <summary>
    ///     Adds up amounts, each with the number of cards in the hand that it counts.
    /// </summary>
    public static Sum Of(IEnumerable<(int Cards, int Amount)> causes)
    {
        Sum sum = default;

        foreach ((int cards, int amount) in causes)
        {
            if (amount == 0)
                continue;

            bool isForEach = cards > 0 && amount % cards == 0;
            sum = (isForEach, amount > 0) switch
            {
                (true, true) => sum with { FromHand = new SumTerm(sum.FromHand.Amount + amount, cards) },
                (true, false) => sum with { ToHand = new SumTerm(sum.ToHand.Amount + amount, cards) },
                (false, true) => sum with { Gain = new SumTerm(sum.Gain.Amount + amount, 0) },
                _ => sum with { Damage = new SumTerm(sum.Damage.Amount + amount, 0) },
            };
        }

        return sum;
    }
}
