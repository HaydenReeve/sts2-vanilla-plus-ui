using System.Collections.Generic;

using Shouldly;

using VanillaPlusUI.Core.Reports;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     What the count of a fight says of its rounds.
/// </summary>
public class FightCountTests
{
    [Fact]
    public void ARoundIsWrongOrMarkedOrRight()
    {
        FightCount count = new FightCount()
            .With(true, [])
            .With(true, ["RELIC.A", "RELIC.A", "POWER.B"])
            .With(false, ["RELIC.A"])
            .With(false, []);

        (count.Rounds, count.WrongRounds, count.MarkedRounds).ShouldBe((4, 2, 1));
        count.Causes.ShouldBe(new Dictionary<string, int> { ["RELIC.A"] = 2, ["POWER.B"] = 1 });
    }
}
