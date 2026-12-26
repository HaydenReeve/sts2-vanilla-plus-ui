using Shouldly;

using VanillaPlusUI.Core.Display;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     What a creature's shield says between two forecasts.
/// </summary>
public class ShieldBlockTests
{
    /// <summary>
    ///     A card that gives 5 block shows 19 on a creature with 14, for as long as it has the 14.
    /// </summary>
    [Fact]
    public void AHoveredCardsBlockShowsUntilTheBlockChanges()
    {
        ShieldBlock hovered = new(19, 14);

        hovered.FromCard.ShouldBeTrue();
        hovered.After(14).ShouldBe(hovered);
    }

    /// <summary>
    ///     A hit, a potion, and a hit that breaks the block each leave the game's own number, in its own
    ///     colour, with and without a hovered card.
    /// </summary>
    [Theory]
    [InlineData(12, 12, 6)]
    [InlineData(5, 5, 17)]
    [InlineData(12, 12, 0)]
    [InlineData(19, 14, 19)]
    public void ABlockThatChangesIsTheGamesOwn(int shown, int had, int now)
    {
        ShieldBlock after = new ShieldBlock(shown, had).After(now);

        after.Shown.ShouldBe(now);
        after.FromCard.ShouldBeFalse();
    }

    /// <summary>
    ///     The shield keeps its colours for the block that the hits leave, out of what it says. The
    ///     whole shield is dark only when nothing is left, and more block than it says keeps it
    ///     whole.
    /// </summary>
    [Theory]
    [InlineData(8, null, 1f)]
    [InlineData(8, 8, 1f)]
    [InlineData(8, 2, 0.25f)]
    [InlineData(8, 12, 1f)]
    [InlineData(40, 1, 0.12f)]
    [InlineData(8, 0, 0f)]
    public void TheShieldShowsTheBlockLeft(int shown, int? left, float share)
    {
        new ShieldBlock(shown, 8) { Left = left }.Share.ShouldBe(share);
    }

    /// <summary>
    ///     8 of the 13 block come from the creature and 5 from a hovered card, and hits will take 6. Once
    ///     the card is played nothing else changes. A potion's block is left over whole, and a hit that
    ///     lands takes only what it was going to.
    /// </summary>
    [Theory]
    [InlineData(8, 7)]
    [InlineData(13, 7)]
    [InlineData(25, 19)]
    [InlineData(10, 7)]
    [InlineData(7, 7)]
    [InlineData(2, 2)]
    public void TheBlockLeftFollowsTheBlock(int now, int left)
    {
        new ShieldBlock(13, 8) { Left = 7 }.After(now).Left.ShouldBe(left);
    }

    /// <summary>
    ///     A forecast that is out of date stays so, also when the block comes back to what it was.
    /// </summary>
    [Fact]
    public void AForecastOutOfDateDoesNotComeBack()
    {
        new ShieldBlock(19, 14).After(8).After(14).ShouldBe(new ShieldBlock(14, 14));
    }
}
