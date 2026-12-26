using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Tests;

public class BlockCoverTests
{
    [Fact]
    public void TheShieldIsWholeOnlyWhenNoAttackGetsThrough()
    {
        // 14 block with 4 to come, against 24 damage. Poison takes 3 whatever the block is.
        BlockCover cover = BlockCover.Of(14, 4, [Ends(71, (HpLoss.ATTACK, 6), (POISON, 3))]);

        Assert.Equal(6, cover.Through);
        Assert.Equal((0.8f * 14) / 24, cover.Held, 5);
        Assert.Equal((0.8f * 18) / 24, cover.Level, 5);
        Assert.Equal(1f, BlockCover.Of(24, 0, [Ends(77, (POISON, 3))]).Level);
    }

    [Fact]
    public void OnePointShortStillLeavesAGap()
    {
        Assert.InRange(BlockCover.Of(999, 0, [Ends(79, (HpLoss.ATTACK, 1))]).Level, 0.75f, 0.8f);
    }

    [Fact]
    public void BlockThatIsAllStillToComeHoldsNothingYet()
    {
        BlockCover cover = BlockCover.Of(0, 5, [Ends(80)]);

        Assert.Equal(0f, cover.Held);
        Assert.Equal(1f, cover.Level);
        Assert.Equal(1f, cover.Land(5).Held);
    }

    [Fact]
    public void BlockThatArrivesFillsTheShieldTowardsTheSameLevel()
    {
        BlockCover cover = BlockCover.Of(14, 9, [Ends(76, (HpLoss.ATTACK, 1))]);

        BlockCover landed = cover.Land(4);

        Assert.Equal(new BlockCover(18, 5, 1), landed);
        Assert.Equal(cover.Level, landed.Level);
        Assert.True(landed.Held > cover.Held);
    }

    [Fact]
    public void OnlyTheAttackDamagePastZeroGotThrough()
    {
        // The attack goes 6 past zero HP, and Poison would take 5 more.
        HpOutcome killed = new(0, 1d, [new HpLoss(HpLoss.ATTACK, 9)], 0, 11) { AttackOverkill = 6 };
        HpOutcome poisoned = new(0, 1d, [new HpLoss(POISON, 9)], 0, 6);

        Assert.Equal(15, BlockCover.Of(3, 0, [new CreatureForecast([killed])]).Through);
        Assert.Equal(0, BlockCover.Of(3, 0, [new CreatureForecast([poisoned])]).Through);
    }

    [Fact]
    public void AnUnlikelyHitStillLeavesAGap()
    {
        CreatureForecast forecast = new(
            [new HpOutcome(80, 0.64, []), new HpOutcome(69, 0.36, [new HpLoss(HpLoss.ATTACK, 11)])]
        );

        Assert.Equal(11, BlockCover.Of(5, 0, [forecast]).Through);
    }

    [Fact]
    public void AHitThatASummonTakesGotPastYourBlock()
    {
        Assert.Equal(7, BlockCover.Of(5, 0, [Ends(80), Ends(3, (HpLoss.ATTACK, 7))]).Through);
    }

    private static CreatureForecast Ends(int hp, params (string Source, int Amount)[] losses)
    {
        return new CreatureForecast([new HpOutcome(hp, 1d, [.. losses.Select(l => new HpLoss(l.Source, l.Amount))])]);
    }
}
