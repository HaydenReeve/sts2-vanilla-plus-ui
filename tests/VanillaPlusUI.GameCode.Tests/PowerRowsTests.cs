using Godot;

using VanillaPlusUI.Display;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>Where the power icons under a bar go.</summary>
public class PowerRowsTests
{
    /// <summary>
    ///     Six icons fit under your bar, and the seventh starts another row.
    /// </summary>
    [GameFact]
    public void TheRowsStayUnderTheBar()
    {
        Assert.Equal(new Vector2(3f, 19f), PowerRows.PlaceOf(0, 242f));
        Assert.Equal(new Vector2(193f, 19f), PowerRows.PlaceOf(5, 242f));
        Assert.Equal(new Vector2(3f, 59f), PowerRows.PlaceOf(6, 242f));

        // A bar too narrow for one icon still has one in each row.
        Assert.Equal(new Vector2(3f, 99f), PowerRows.PlaceOf(2, 30f));
    }
}
