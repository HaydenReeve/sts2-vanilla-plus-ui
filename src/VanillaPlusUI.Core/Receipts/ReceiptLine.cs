using System.Collections.Generic;
using System.Linq;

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
    ///     An effect such as Doom came due and left the creature alive. The line's amount is the HP that
    ///     it kills at.
    /// </summary>
    Spared,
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
/// <param name="Share">
///     The whole number this modifier adds, below zero when it takes some away. Each running total
///     drops its fraction, as the game drops it from the final damage, so a fraction counts for the
///     modifier that completes it, and the shares always add up to the whole change. A running total
///     below zero counts as zero, although the game goes on from below zero: 5 damage that loses 8 and
///     then gains 5 comes to 2, and its shares read -5 and +2.
/// </param>
public sealed record Modifier(string? Source, int Share)
{
    /// <summary>
    ///     Returns one modifier for each source in <paramref name="modifiers"/>, with its shares added up.
    /// </summary>
    internal static List<Modifier> Totals(IEnumerable<Modifier> modifiers)
    {
        return modifiers.GroupBy(m => m.Source).Select(m => new Modifier(m.Key, m.Sum(e => e.Share))).ToList();
    }
}

/// <summary>
///     One thing that happened to the creature, or several alike in a row.
/// </summary>
/// <param name="Moment">The part of the round it happened in.</param>
/// <param name="Event">What happened.</param>
/// <param name="Source">
///     What caused it, named as <see cref="HpLoss.Source"/> names it. <see langword="null"/> when the
///     reader named nothing, and for block that clears, which is the game's own rule.
/// </param>
/// <param name="Amount">
///     The whole damage, healing, or block before any modifier, the HP cap, or anything it is spent
///     on. With each <see cref="Modifier.Share"/> of <see cref="Modifiers"/>, it adds up to what the
///     game dealt or gave. It is zero for a kill and for block that clears, which take whatever is
///     left.
/// </param>
public sealed record ReceiptLine(ReceiptMoment Moment, ReceiptEvent Event, string? Source, int Amount)
{
    /// <summary>
    ///     The creature that dealt the hit, or <see langword="null"/> for anything else.
    /// </summary>
    public CreatureId? Dealer { get; init; }

    /// <summary>
    ///     What changed <see cref="Amount"/>, in the order the game applied them.
    /// </summary>
    public IReadOnlyList<Modifier> Modifiers { get; init; } = [];

    /// <summary>
    ///     The change in HP, below zero for a loss.
    /// </summary>
    public int HpChange { get; init; }

    /// <summary>
    ///     The change in block, below zero when it is spent on a hit or clears. What clears is the block
    ///     that nothing used.
    /// </summary>
    public int BlockChange { get; init; }

    /// <summary>
    ///     The creature's HP after this line. At zero the creature is dead, and what follows shows what it
    ///     still needed.
    /// </summary>
    public int HpAfter { get; init; }

    /// <summary>The creature's block after this line.</summary>
    public int BlockAfter { get; init; }

    /// <summary>
    ///     How many alike in a row the line stands for. <see cref="Amount"/> and <see cref="Modifiers"/>
    ///     are for each one, and every other number covers them all.
    /// </summary>
    public int Times { get; init; } = 1;

    /// <summary>
    ///     How much more HP this adds to what the creature needs. Over all lines it adds up to
    ///     <see cref="HpOutcome.Overkill"/>, so it is below zero on a line that brings the creature back.
    /// </summary>
    public int Overkill { get; init; }

    /// <summary>
    ///     How much of the hit another creature's block stopped before the rest came to this one, as when a
    ///     summon takes what gets past its owner's block.
    /// </summary>
    public int OthersBlock { get; init; }

    /// <summary>
    ///     What changed the HP lost to the hits once block had taken its part, such as Buffer, with one
    ///     entry for each source. When a summon stands in for its owner, it holds what changed the
    ///     summon's part too.
    /// </summary>
    public IReadOnlyList<Modifier> HpModifiers { get; init; } = [];

    /// <summary>
    ///     The chance that this happens as many times as the line says, with the same <see cref="Amount"/>
    ///     and <see cref="Modifiers"/>. What it costs can differ, because that depends on the lines before
    ///     it. When a later line says the same again, it has the chance that both happen. The share of any
    ///     unlikely ways the forecast dropped is missing from it, as from <see cref="HpOutcome.Chance"/>.
    /// </summary>
    public double Chance { get; init; } = 1d;

    /// <summary>
    ///     Whether every way the round can go has this line.
    /// </summary>
    public bool Certain => HpOutcome.IsCertain(Chance);

    /// <summary>
    ///     Whether the creature's own block stopped the hits, or a part of them.
    /// </summary>
    public bool MeetsBlock => Event == ReceiptEvent.Hit && BlockChange < 0;

    /// <summary>
    ///     The HP it costs, with what would still have to be stopped after a death.
    /// </summary>
    public int Loss => Overkill - HpChange;

    /// <summary>
    ///     The damage of every hit, with what modifiers do to it, before any block.
    /// </summary>
    public int Damage => (Amount + Modifiers.Sum(m => m.Share)) * Times;

    /// <summary>
    ///     Whether it is block that <paramref name="source"/> gives.
    /// </summary>
    public bool IsBlockFrom(string? source)
    {
        return source is not null && Source == source && Event == ReceiptEvent.BlockGained;
    }
}
