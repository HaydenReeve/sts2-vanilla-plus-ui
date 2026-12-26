using System;
using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Where the line has a question mark for something that the forecast leaves out, when nothing on
///     it costs HP.
/// </summary>
public class DoubtTests
{
    private const string SOURCE = "POWER.UNREADABLE";

    [GameFact]
    public void OnlyThePlayersHaveAMarkWithoutANumber()
    {
        using Fight fight = new(playerCount: 2);
        ForecastResult result = fight.Forecast()!;
        Dictionary<CreatureId, CreatureForecast> unread = result.Creatures.ToDictionary(
            c => c.Key,
            c => c.Value with { NotPreviewed = [SOURCE] }
        );

        ForecastDisplay.Show(result with { Creatures = unread });

        LineOf(fight.You)!.InDoubt.ShouldBeTrue();
        LineOf(fight.Others.First())!.InDoubt.ShouldBeTrue();
        LineOf(fight.Enemies[0]).ShouldBeNull();
        CreatureForecast enemy = unread[CreatureMap.IdOf(fight.Enemies[0])];
        TipText.Of(enemy, null, 40, null)!.NotCounted.ShouldBe([SOURCE]);
        ForecastDisplay.Show(null);
    }

    /// <summary>
    ///     Stampede plays attacks at random as its owner's turn ends, so any enemy can be hit. Feel No
    ///     Pain only gives its owner block, for the card that Tyranny exhausts.
    /// </summary>
    [GameTheory]
    [InlineData(new[] { typeof(StampedePower) }, "POWER.STAMPEDE_POWER", true)]
    [InlineData(new[] { typeof(FeelNoPainPower), typeof(TyrannyPower) }, "POWER.FEEL_NO_PAIN_POWER", false)]
    public void AnEffectMarksEveryoneThatItMayReach(Type[] held, string source, bool reachesEnemies)
    {
        using Fight fight = new(2, 10, 2);
        Creature other = fight.Others.Single();
        foreach (Type power in held)
            fight.Give(other, power, 1);

        ForecastResult result = fight.Forecast()!;

        Sources(other).ShouldBe([source]);
        Sources(fight.You).ShouldBeEmpty();
        foreach (Creature enemy in fight.Enemies)
        {
            Sources(enemy).ShouldBe(reachesEnemies ? [source] : []);
            if (reachesEnemies)
                TipText.Of(result.For(CreatureMap.IdOf(enemy)), null, 40, null)!.NotCounted.ShouldBe([source]);
        }

        return;

        IReadOnlyList<string> Sources(Creature creature)
        {
            return result.For(CreatureMap.IdOf(creature)).NotPreviewed;
        }
    }

    private static LineText? LineOf(Creature creature)
    {
        return (LineText?)AccessTools
            .Method(typeof(ForecastDisplay), "TextWithoutResult")
            .Invoke(null, [creature, new HashSet<PowerModel>()]);
    }
}
