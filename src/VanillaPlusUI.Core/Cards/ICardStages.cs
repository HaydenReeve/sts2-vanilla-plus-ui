using System.Collections.Generic;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Cards;

/// <summary>
///     The game's modifiers for the block and the powers a card gives, which the adapter supplies from
///     the game's own hooks. Each one reads the creatures' state from the ledger it is given and
///     changes nothing.
/// </summary>
public interface ICardStages
{
    /// <summary>
    ///     Applies every block modifier, such as Dexterity and Frail, to <paramref name="amount"/> block.
    /// </summary>
    int ModifyBlock(CreatureId target, decimal amount, DamageFlags flags, Ledger ledger);

    /// <summary>
    ///     Returns what comes of <paramref name="change"/> once the target's powers have had their say,
    ///     such as a lost Artifact stack in place of a debuff. <paramref name="fromCard"/> says whether
    ///     the card itself gives the power.
    /// </summary>
    IReadOnlyList<ForecastEffect> ModifyPower(ChangePower change, bool fromCard, Ledger ledger);
}
