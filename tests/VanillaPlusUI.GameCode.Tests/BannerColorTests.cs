using System;

using Godot;

using Shouldly;

using VanillaPlusUI.Display;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     The colour of the border around a small card.
/// </summary>
public class BannerColorTests
{
    /// <summary>
    ///     The border has the colour that the game's own shader gives the banner of each kind of card.
    /// </summary>
    [GameTheory]
    [InlineData(1f, 1f, 1f, 96, 193, 199)]
    [InlineData(0.634f, 0.35f, 0.8f, 141, 133, 99)]
    [InlineData(0.27f, 1.1f, 0.9f, 176, 111, 255)]
    [InlineData(0.563f, 1.198f, 1.14f, 255, 170, 78)]
    public void TheBorderHasTheColourOfTheBanner(float h, float s, float v, int red, int green, int blue)
    {
        Color border = BannerColor.Of(h, s, v);

        Math.Abs((border.R * 255f) - red).ShouldBeLessThan(2f);
        Math.Abs((border.G * 255f) - green).ShouldBeLessThan(2f);
        Math.Abs((border.B * 255f) - blue).ShouldBeLessThan(2f);
    }
}
