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
    ///     A forecast that is out of date stays so, also when the block comes back to what it was.
    /// </summary>
    [Fact]
    public void AForecastOutOfDateDoesNotComeBack()
    {
        new ShieldBlock(19, 14).After(8).After(14).ShouldBe(new ShieldBlock(14, 14));
    }
}
