using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Counts the work of a forecast, which has to fit between two frames.
/// </summary>
public class CostTests
{
    /// <summary>The model the tests add to the game's own.</summary>
    public static Type Added => typeof(CountingPower);

    /// <summary>
    ///     Each Lightning can hit any of the enemies, and a second one makes many more branches of the
    ///     same hits.
    /// </summary>
    [GameFact]
    public void AHitIsWorkedOutOnceHoweverManyBranchesHaveIt()
    {
        int once = QuestionsWith(1);

        once.ShouldBeGreaterThan(0);
        QuestionsWith(2).ShouldBe(once);

        static int QuestionsWith(int orbs)
        {
            using Fight fight = new(3);
            fight.Give<CountingPower>(fight.You, 1);
            for (int i = 0; i < orbs; i++)
                fight.AddOrb(typeof(LightningOrb), orbs);

            CountingPower.Questions = 0;
            fight.Forecast();
            return CountingPower.Questions;
        }
    }

    [GameFact]
    public void OnlyWhatHasAnAnswerIsAskedAboutAHit()
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(TungstenRod));
        fight.Add(PileType.Draw, typeof(StrikeIronclad));
        (Ledger ledger, CreatureMap map) = LedgerReader.Read(fight.You.CombatState!);

        List<AbstractModel> asked = new LedgerListeners(fight.Me.RunState, fight.You.CombatState!, map, ledger)
            .For(ledger)
            .Run.IterateHookListeners(fight.You.CombatState)
            .ToList();

        asked.ShouldContain(l => l is TungstenRod);
        asked.ShouldNotContain(l => l is StrikeIronclad);
    }

    /// <summary>
    ///     Counts how often the game asks it about damage, and changes none.
    /// </summary>
    private sealed class CountingPower : PowerModel
    {
        public static int Questions { get; set; }

        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override decimal ModifyDamageAdditive(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay
        )
        {
            Questions++;
            return 0m;
        }
    }
}
