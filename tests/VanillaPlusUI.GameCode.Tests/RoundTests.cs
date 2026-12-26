using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Compares rounds with a few hand-picked effects, and shows how to add another.
/// </summary>
public class RoundTests
{
    [GameFact]
    public void PlatingTakesPartOfTheAttack()
    {
        using Fight fight = new(damage: 10);
        fight.Give<PlatingPower>(fight.You, 4);

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(74, fight.You.CurrentHp);
    }

    [GameFact]
    public void ACardChangesTheRestOfTheRound()
    {
        // Weak cuts the 10 to 7, and the 5 block takes that to 2.
        using Fight fight = new(damage: 10);
        fight.Give<WeakPower>(fight.Enemies[0], 1);
        CardModel defend = fight.Add(PileType.Hand, typeof(DefendIronclad));

        Assert.Empty(fight.Play(defend).Differences);
        Assert.Equal(78, fight.You.CurrentHp);
    }
}
