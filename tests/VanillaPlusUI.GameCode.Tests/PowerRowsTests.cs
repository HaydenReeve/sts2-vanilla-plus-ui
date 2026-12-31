using Godot;

using VanillaPlusUI.Display;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Where the power icons under a bar go.
/// </summary>
public class PowerRowsTests
{
    /// <summary>
    ///     Six icons fit under your bar, and the seventh starts another row.
    /// </summary>
    [GameFact]
    public void TheRowsStayUnderTheBar()
    {
        Assert.Equal(new Vector2(3f, 19f), PowerRows.PlaceOf(0, new Vector2(242f, 16f)));
        Assert.Equal(new Vector2(193f, 19f), PowerRows.PlaceOf(5, new Vector2(242f, 16f)));
        Assert.Equal(new Vector2(3f, 59f), PowerRows.PlaceOf(6, new Vector2(242f, 16f)));

        // Under a taller bar, they are lower.
        Assert.Equal(new Vector2(3f, 33f), PowerRows.PlaceOf(0, new Vector2(242f, 30f)));

        // A bar too narrow for one icon still has one in each row.
        Assert.Equal(new Vector2(3f, 99f), PowerRows.PlaceOf(2, new Vector2(30f, 16f)));
    }
}
