using System.Linq;

using Shouldly;

using VanillaPlusUI.Core.Display;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     What the display makes, and what it uses again.
/// </summary>
public class ReusedTests
{
    /// <summary>
    ///     A second picture of the same size makes nothing, and gets the same things in the same order.
    /// </summary>
    [Fact]
    public void ASecondPictureMakesNothingNew()
    {
        int made = 0;
        Reused<object> labels = new(Make, 2);
        object[] first = Draw(3);

        object[] second = Draw(3);

        made.ShouldBe(3);
        second.ShouldBe(first);

        object[] Draw(int count)
        {
            labels.Restart();
            return Enumerable.Range(0, count).Select(_ => labels.Take()).ToArray();
        }

        object Make()
        {
            made++;
            return new object();
        }
    }

    /// <summary>
    ///     A smaller picture leaves the rest over, so that the display can hide them.
    /// </summary>
    [Fact]
    public void ASmallerPictureLeavesTheRestOver()
    {
        int made = 0;
        Reused<int> labels = new(() => made++, 3);

        labels.Take().ShouldBe(0);
        labels.Spare.ShouldBe([1, 2]);

        labels.Restart();
        labels.Spare.ShouldBe([0, 1, 2]);
    }
}
