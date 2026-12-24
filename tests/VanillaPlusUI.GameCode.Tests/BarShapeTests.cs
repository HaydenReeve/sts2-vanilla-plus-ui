using VanillaPlusUI.Display;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>Where HP ends on a health bar.</summary>
public class BarShapeTests
{
    [Fact]
    public void HpEndsWhereTheGameFillsTheBarTo()
    {
        BarShape bar = new(242f, 60, 80);

        Assert.Equal(179f, bar.End);
        Assert.Equal(63f, bar.EndOf(20));
        Assert.Equal(bar.EndOfFill(20), bar.EndOf(20));
        Assert.Equal(bar.End, bar.EndOf(75));
    }

    [Theory]
    [InlineData(400, 400, 399, 401f)]
    [InlineData(2, 80, 1, 11f)]
    [InlineData(80, 80, 1, 12f)]
    public void ALossAndTheHpThatStaysAreNeverTooShortToSee(int hp, int maxHp, int left, float end)
    {
        BarShape bar = new(412f, hp, maxHp);

        Assert.Equal(end, bar.EndOf(left));
        Assert.True(bar.EndOf(left) <= bar.End - 6f);
    }

    [Fact]
    public void ACreatureThatDiesHasNoFillLeft()
    {
        Assert.True(new BarShape(242f, 60, 80).EndOf(0) < BarShape.LEFT);
    }

    [Fact]
    public void DoubtIsNeverTooShortToSee()
    {
        BarShape bar = new(242f, 60, 80);

        Assert.Equal(bar.EndOf(20) + 8f, bar.EndOfDoubt(20, 21));
        Assert.Equal(bar.EndOf(40), bar.EndOfDoubt(20, 40));
        Assert.Equal(bar.EndOf(20), bar.EndOfDoubt(20, 20));
    }
}
