using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Rounds where the order in which effects act decides the HP they leave.
/// </summary>
public class OrderTests
{
    [GameFact]
    public void ConstrictEndsWhenItsGiverDies()
    {
        using Fight fight = new(enemies: 2, damage: 0);
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.AddOrb(typeof(GlassOrb), 1).Give<ConstrictPower>(fight.You, 3);

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(80, fight.You.CurrentHp);
    }

    [GameFact]
    public void LoopTriggersWithoutTheFocusThatWoreOff()
    {
        using Fight fight = new(damage: 0);
        fight.AddOrb(typeof(LightningOrb), 1);
        // Hotfix gives the Focus itself.
        fight.Give<HotfixPower>(fight.You, 2).Give<LoopPower>(fight.You, 1);

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(32, fight.Enemies[0].CurrentHp);
    }
}
