using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Counts the work of a forecast, which has to fit between two frames.
/// </summary>
public class CostTests
{
    /// <summary>
    ///     The model the tests add to the game's own.
    /// </summary>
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
    ///     A move's code is read once for all the branches that answer what it asks the same way. Noisebot
    ///     asks only who the players are, and Guardbot which of its side are alive.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Noisebot), true)]
    [InlineData(typeof(Guardbot), false)]
    public void AMoveIsReadAgainOnlyWhereARoundChangesItsAnswers(Type type, bool holdsAfterADeath)
    {
        using Fight fight = new();
        CombatState combat = (CombatState)fight.You.CombatState!;
        MonsterModel monster = ModelDb.GetById<MonsterModel>(ModelDb.GetId(type)).ToMutable();
        combat.AddCreature(combat.CreateCreature(monster, CombatSide.Enemy, null));
        monster.SetUpForCombat();
        monster.RollMove(combat.PlayerCreatures);
        (Ledger ledger, CreatureMap map) = LedgerReader.Read(combat);
        LedgerListeners listeners = new(fight.Me.RunState, combat, map, ledger);
        FightVocabulary vocabulary = new(
            combat,
            ledger,
            listeners,
            new PlayerTurns(combat, null),
            RoundStep.EnemyActions,
            monster
        );
        Lambda move = FightCode.Of(monster.NextMove);

        ModelCode
            .Follow(new CodeTracer(vocabulary), move.Method, [move.Target, combat.PlayerCreatures.ToArray<object?>()])
            .ShouldNotBeNull();

        CreatureId other = CreatureMap.IdOf(fight.Enemies[0]);
        vocabulary.Holds(ledger.With(ledger[other] with { Block = 7 })).ShouldBeTrue();
        vocabulary.Holds(ledger.With(ledger[other] with { Hp = 0 })).ShouldBe(holdsAfterADeath);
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
