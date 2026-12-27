using System;
using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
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
    ///     Stampede plays attacks at random as its owner's turn ends, so any enemy can be hit. What it
    ///     then does to the other player can change, because the hit may kill it or weaken it. Feel No
    ///     Pain gives block for the card that Tyranny exhausts, but not before the next turn starts.
    /// </summary>
    [GameTheory]
    [InlineData(new[] { typeof(StampedePower) }, "POWER.STAMPEDE_POWER")]
    [InlineData(new[] { typeof(FeelNoPainPower), typeof(TyrannyPower) }, null)]
    public void AnEffectMarksEveryoneThatItMayReach(Type[] held, string? source)
    {
        using Fight fight = new(2, 10, 2);
        Creature other = fight.Others.Single();
        foreach (Type power in held)
            fight.Give(other, power, 1);

        ForecastResult result = fight.Forecast()!;

        string[] marks = source is null ? [] : [source];
        Sources(other).ShouldBe(marks);
        Sources(fight.You).ShouldBe(marks);

        foreach (Creature enemy in fight.Enemies)
        {
            Sources(enemy).ShouldBe(marks);
            if (source is not null)
                TipText.Of(result.For(CreatureMap.IdOf(enemy)), null, 40, null)!.NotCounted.ShouldBe(marks);
        }

        return;

        IReadOnlyList<string> Sources(Creature creature)
        {
            return result.For(CreatureMap.IdOf(creature)).NotPreviewed;
        }
    }

    /// <summary>
    ///     I Am Invincible plays itself when it is on top of the draw pile, whose order is hidden. The
    ///     block it gives sets off Juggernaut, which hits any enemy, and Beacon of Hope, which shares it.
    /// </summary>
    [GameTheory]
    [InlineData(null, false, false)]
    [InlineData(typeof(BeaconOfHopePower), true, false)]
    [InlineData(typeof(JuggernautPower), true, true)]
    public void BlockInDoubtMarksWhatItsAnswersReach(Type? power, bool marksFriend, bool marksEnemy)
    {
        using Fight fight = new(1, 10, 2);
        CardModel card = fight.Add(PileType.Draw, typeof(IAmInvincible));
        if (power is not null)
            _ = fight.Give(fight.You, power, 1);

        ForecastResult result = fight.Forecast()!;

        SourcesOf(fight.You).ShouldBe([card.Id.ToString()]);
        SourcesOf(fight.Others.Single()).Count.ShouldBe(marksFriend ? 1 : 0);
        SourcesOf(fight.Enemies[0]).Count.ShouldBe(marksEnemy ? 1 : 0);

        IReadOnlyList<string> SourcesOf(Creature creature)
        {
            return result.For(CreatureMap.IdOf(creature)).NotPreviewed;
        }
    }

    /// <summary>
    ///     The game's own code for Ravenous fails on anything but a Corpse Slug, so nobody can say what
    ///     the death of another enemy does to this one.
    /// </summary>
    [GameFact]
    public void APowerOnTheWrongEnemyIsMarkedWithoutAFault()
    {
        using Fight fight = new(2);
        _ = fight.Give<RavenousPower>(fight.Enemies[0], 2);
        Fight.SetHp(fight.Enemies[1], 3, 40);
        _ = fight.Give<PoisonPower>(fight.Enemies[1], 4);
        int faults = ForecastLog.Faults;

        ForecastResult result = fight.Forecast()!;

        ForecastLog.Faults.ShouldBe(faults);
        result.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed.ShouldBe(["POWER.RAVENOUS_POWER"]);
    }

    private static LineText? LineOf(Creature creature)
    {
        return (LineText?)AccessTools
            .Method(typeof(ForecastDisplay), "TextWithoutResult")
            .Invoke(null, [creature, new HashSet<PowerModel>()]);
    }
}
