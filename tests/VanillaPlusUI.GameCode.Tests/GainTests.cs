using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;

using Shouldly;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     The line of a round that leaves a creature with more HP than it has now.
/// </summary>
public class GainTests
{
    /// <summary>
    ///     42 HP, 8 block, 3 Plating, and 8 Regen, against a Weak enemy that attacks for 3 eight times.
    ///     The round ends on 45 HP.
    /// </summary>
    [GameFact]
    public void ARoundThatGivesHpBackShowsTheGain()
    {
        using Fight fight = Regen(8, 3);
        fight.Attack(fight.Enemies[0], 3, 8).Give<WeakPower>(fight.Enemies[0], 1);

        LineText? line = LineOf(fight.You, fight.Forecast()!);

        fight.AssertRight(45);
        line.ShouldNotBeNull();
        line.HasResult.ShouldBeTrue();
        line.Loss.ShouldBe(-3);
    }

    /// <summary>
    ///     A Defend turns a loss of 2 into a gain of 3. With 4 more block it turns a gain of 2 into one of
    ///     7.
    /// </summary>
    [GameFact]
    public void ACardThatAddsToAGainMakesTheLineBetter()
    {
        using Fight fight = Regen(3, 3);
        fight.Attack(fight.Enemies[0], 2, 8);
        CardModel defend = fight.Add(PileType.Hand, typeof(DefendIronclad));

        Hovered().ShouldBe((-3, Change.Better));
        fight.You.GainBlockInternal(4);
        Hovered().ShouldBe((-7, Change.Better));
        return;

        (int, Change) Hovered()
        {
            LineText line = LineOf(fight.You, fight.Preview(defend).Result!, fight.Forecast(), defend)!;
            return (line.Loss, line.ResultChange);
        }
    }

    /// <summary>
    ///     An enemy with 3 Poison and 8 Regen ends with 5 HP more, and one without either has no line.
    /// </summary>
    [GameFact]
    public void AnEnemyThatHealsShowsTheGain()
    {
        using Fight fight = new(2);
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(enemy, 20, 50);
        fight.Give<PoisonPower>(enemy, 3).Give<RegenPower>(enemy, 8);

        LineText line = LineOf(enemy, fight.Forecast()!)!;

        line.HasHeart.ShouldBeTrue();
        line.Loss.ShouldBe(-5);
        line.Terms.Select(t => t.Term.Amount).ShouldBe([-3, 8]);
        LineOf(fight.Enemies[1], fight.Forecast()!).ShouldBeNull();
    }

    /// <summary>
    ///     Random hits may leave an enemy that heals with more HP or less, and a range from a gain to a
    ///     loss can't be read. Its line has the worst case and a question mark instead.
    /// </summary>
    [GameFact]
    public void RandomHitsOnAnEnemyThatHealsHaveNoRange()
    {
        using Fight fight = new(3);
        fight.Me.PlayerCombatState!.GainStars(5);
        foreach (Creature enemy in fight.Enemies)
            Fight.SetHp(enemy, 60, 100);
        fight.Give<RegenPower>(fight.Enemies[0], 8);
        CardModel stardust = fight.Add(PileType.Hand, typeof(Stardust));
        ForecastRun run = fight.Preview(stardust);

        LineText healed = LineOf(fight.Enemies[0], run.Result!, fight.Forecast(), stardust, run.RandomHits)!;
        LineText hurt = LineOf(fight.Enemies[1], run.Result!, fight.Forecast(), stardust, run.RandomHits)!;

        (healed.Range, healed.Loss, healed.InDoubt).ShouldBe((null, 17, true));
        hurt.Range.ShouldBe("5\u201310");
    }

    private static Fight Regen(int block, int plating)
    {
        Fight fight = new();
        Fight.SetHp(fight.You, 42, 112);
        fight.You.GainBlockInternal(block);
        fight.Give<RegenPower>(fight.You, 8);
        fight.Give<PlatingPower>(fight.You, plating);
        return fight;
    }

    /// <summary>
    ///     Writes the line of <paramref name="creature"/> with the display's own steps, and with
    ///     <paramref name="card"/> hovered when there is one.
    /// </summary>
    private static LineText? LineOf(
        Creature creature,
        ForecastResult result,
        ForecastResult? before = null,
        CardModel? card = null,
        RandomHits? hits = null
    )
    {
        string? cardId = card?.Id.ToString();
        ForecastDisplay.Show(result, before, cardId, randomHits: hits);

        try
        {
            Sum? sum = (Sum?)Call("SumOf", creature, result, cardId);
            if (sum?.HasResult != true)
                return (LineText?)Call("TextWithoutResult", creature, new HashSet<PowerModel>());

            return (LineText?)(Call("OddsOf", creature, sum)
                ?? Call("TextOf", creature, sum, before is null ? null : Call("SumOf", creature, before, null)));
        }
        finally
        {
            ForecastDisplay.Show(null);
        }

        static object? Call(string name, params object?[] values)
        {
            return AccessTools.Method(typeof(ForecastDisplay), name).Invoke(null, values);
        }
    }
}
