using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     What happened to the creature on one line of its receipt.
/// </summary>
public enum ReceiptEvent
{
    /// <summary>
    ///     Damage landed. It can cost block, HP, both, or neither.
    /// </summary>
    Hit,

    /// <summary>The creature regained HP.</summary>
    Healed,

    /// <summary>The creature gained block.</summary>
    BlockGained,

    /// <summary>
    ///     The creature's block cleared as its turn started.
    /// </summary>
    BlockCleared,

    /// <summary>
    ///     An effect such as Doom took all the HP the creature had left.
    /// </summary>
    Killed,

    /// <summary>
    ///     The creature died. It follows the line that took its last HP, and nothing follows it.
    /// </summary>
    Died,
}

/// <summary>
///     The part of the round a line happens in, in the order they come. The lines of one moment keep
///     the game's order.
/// </summary>
public enum ReceiptMoment
{
    /// <summary>
    ///     The players' turn ends, from their turn-end powers to the debuffs that act after it.
    /// </summary>
    PlayerTurnEnd,

    /// <summary>
    ///     The enemies' turn starts: their block clears, then their Poison ticks.
    /// </summary>
    EnemyTurnStart,

    /// <summary>
    ///     The enemies attack, and what that sets off, such as Thorns.
    /// </summary>
    EnemyActions,

    /// <summary>
    ///     The enemies' turn ends, where Doom kills them.
    /// </summary>
    EnemyTurnEnd,

    /// <summary>
    ///     The players' next turn starts: their block clears, they draw, then their Poison ticks.
    /// </summary>
    PlayerTurnStart,
}

/// <summary>
///     What one of the game's modifiers did to an amount of damage or block.
/// </summary>
/// <param name="Source">
///     The game's model identifier of the power, relic, or other modifier, or <see langword="null"/>
///     when a mod changed the amount without one.
/// </param>
/// <param name="Owner">
///     The creature that holds it, or <see langword="null"/> when no creature does.
/// </param>
/// <param name="Before">The amount it was given.</param>
/// <param name="After">
///     The amount it left, which the next modifier is given.
/// </param>
public sealed record Modifier(string? Source, CreatureId? Owner, decimal Before, decimal After)
{
    /// <summary>
    ///     The whole number this modifier adds, below zero when it takes some away. Each running total
    ///     drops its fraction, as the game drops it from the final damage, so a fraction counts for the
    ///     modifier that completes it, and the shares always add up to the whole change. A share can be
    ///     zero.
    /// </summary>
    public int Share => (int)After - (int)Before;
}

/// <summary>
///     One thing that happened to the creature, or several alike in a row.
/// </summary>
/// <param name="Moment">
///     The part of the round it happened in.
/// </param>
/// <param name="Event">What happened.</param>
/// <param name="Source">
///     What caused it, named as <see cref="HpLoss.Source"/> names it. <see langword="null"/> when the
///     reader named nothing, and for block that clears, which is the game's own rule.
/// </param>
/// <param name="Dealer">
///     The creature that dealt the hit, or <see langword="null"/> for anything else.
/// </param>
/// <param name="HpChange">
///     The change in HP, below zero for a loss.
/// </param>
/// <param name="BlockChange">
///     The change in block, below zero when it is spent on a hit or clears. What clears is the block
///     that nothing used.
/// </param>
/// <param name="HpAfter">The creature's HP after this line.</param>
/// <param name="BlockAfter">The creature's block after this line.</param>
public sealed record ReceiptLine
(
    ReceiptMoment Moment,
    ReceiptEvent Event,
    string? Source,
    CreatureId? Dealer,
    int HpChange,
    int BlockChange,
    int HpAfter,
    int BlockAfter
)
{
    /// <summary>
    ///     How many alike in a row the line stands for. <see cref="HpChange"/> and
    ///     <see cref="BlockChange"/> cover them all, and every other amount is for each one.
    /// </summary>
    public int Times { get; init; } = 1;

    /// <summary>
    ///     The damage, healing, or block before any modifier. Its whole part and each
    ///     <see cref="Modifier.Share"/> of <see cref="Modifiers"/> add up to the whole part of
    ///     <see cref="Amount"/>.
    /// </summary>
    public decimal Unmodified { get; init; }

    /// <summary>
    ///     The damage, healing, or block after <see cref="Modifiers"/>. Damage and what the modifiers pass
    ///     on can hold a fraction, which the game drops when it takes block or HP.
    /// </summary>
    public decimal Amount { get; init; }

    /// <summary>
    ///     What took <see cref="Unmodified"/> to <see cref="Amount"/>, in the order the game applied them.
    /// </summary>
    public IReadOnlyList<Modifier> Modifiers { get; init; } = [];

    /// <summary>
    ///     What changed the HP lost to a hit once block had taken its part, such as Buffer, in the order
    ///     the game applied them.
    /// </summary>
    public IReadOnlyList<Modifier> HpModifiers { get; init; } = [];

    /// <summary>
    ///     Whether block does nothing against the hit, as with Poison.
    /// </summary>
    public bool IgnoresBlock { get; init; }

    /// <summary>
    ///     The creature a hit was aimed at. It isn't this creature when a summon takes a hit for its
    ///     owner, or an owner's block takes one for a summon.
    /// </summary>
    public CreatureId? AimedAt { get; init; }

    /// <summary>
    ///     The creature that lost HP or block to a hit aimed at this one, if any did, such as a summon.
    /// </summary>
    public CreatureId? TakenBy { get; init; }

    /// <summary>
    ///     The chance the round has this line, with the amounts it shows. When the same line comes twice
    ///     in a receipt, the second has the chance that it comes at least twice.
    /// </summary>
    public double Chance { get; init; } = 1d;

    /// <summary>
    ///     Whether every way the round can go has this line.
    /// </summary>
    public bool Certain => HpOutcome.IsCertain(Chance);
}
