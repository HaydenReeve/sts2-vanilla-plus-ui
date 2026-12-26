using System;
using System.Collections.Generic;
using System.Linq;

using Godot;

using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Where the power icons under a bar go, and which of them lie on the line instead.
/// </summary>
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

    /// <summary>
    ///     Plating and Poison leave when the line has their number. Vulnerable counts turns, so it stays.
    /// </summary>
    [GameFact]
    public void OnlyAPowerWhoseNumberTheLineSaysLeavesTheRows()
    {
        using Fight fight = new();
        fight.Give<PlatingPower>(fight.You, 4).Give<PoisonPower>(fight.You, 3).Give<VulnerablePower>(fight.You, 8);
        Term plating = new(PowerKeys.Of<PlatingPower>(), 4);
        Term poison = new(PowerKeys.Of<PoisonPower>(), -3);
        Term attack = new(HpLoss.ATTACK, -16);
        Term vulnerable = new(PowerKeys.Of<VulnerablePower>(), -8) { Of = HpLoss.ATTACK };

        Assert.Equal([typeof(PlatingPower), typeof(PoisonPower)], Said(plating, attack, vulnerable, poison));
        // Something made the Poison cost more, or it is on the line twice, so its own number has to stay.
        Assert.Equal([typeof(PlatingPower)], Said(plating, poison with { Amount = -5 }));
        Assert.Empty(Said(poison, poison with { InDoubt = true }));
        Assert.Empty(Said());

        IEnumerable<Type> Said(params Term[] terms)
        {
            HashSet<PowerModel> said = PowerRows.SaidBy(terms, fight.You.Powers);
            return fight.You.Powers.Where(said.Contains).Select(p => p.GetType());
        }
    }
}
