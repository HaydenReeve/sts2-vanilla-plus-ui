using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Turns;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     A game where nothing changes block, everyone can be hit, and the fight lasts until no enemy is
///     left.
/// </summary>
internal sealed class PlainStages : ITurnStages
{
    public decimal ModifyBlock(CreatureId target, decimal amount, Ledger ledger)
    {
        return amount;
    }

    public bool CanBeHit(CreatureId target, Ledger ledger)
    {
        return true;
    }

    public bool FightContinues(Ledger ledger)
    {
        return ledger.Alive(Side.Enemy).Any();
    }
}
