using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Afflictions;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays a card while something answers a power that the card gives.
/// </summary>
public class CardPowerTests
{
    private const int SHROUD = 4;
    private const int SLEIGHT = 13;

    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(HitAndDoom), typeof(DoomAndSlam), typeof(OpaqueAnswer), typeof(DrawingAnswer),
        typeof(FirstOnlyAnswer), typeof(NotingAnswer),
    ];

    /// <summary>
    ///     Death gives one enemy Doom. Shroud blocks some attacks, and Sleight of Flesh hits that
    ///     enemy.
    /// </summary>
    [GameTheory]
    [InlineData(1, true, false)]
    [InlineData(1, false, true)]
    [InlineData(1, true, true)]
    [InlineData(3, true, false)]
    [InlineData(3, false, true)]
    [InlineData(3, true, true)]
    public void DoomOnOneEnemyIsAnsweredOnce(int enemies, bool shroud, bool sleight)
    {
        using Fight fight = Start(enemies, shroud, sleight);
        IReadOnlyList<Creature> all = fight.Enemies.ToList();

        AssertRight(fight, typeof(Death));

        fight.You.CurrentHp.ShouldBe((80 - (10 * enemies)) + (shroud ? SHROUD : 0));
        all[0].CurrentHp.ShouldBe(200 - (sleight ? SLEIGHT : 0));
        all.Skip(1).ShouldAllBe(e => e.CurrentHp == 200);
    }

    /// <summary>
    ///     Deathbringer gives each enemy Doom, and then makes each Weak. Shroud answers the Doom alone,
    ///     and Sleight of Flesh both.
    /// </summary>
    [GameTheory]
    [InlineData(1, true, false)]
    [InlineData(1, false, true)]
    [InlineData(1, true, true)]
    [InlineData(3, true, false)]
    [InlineData(3, false, true)]
    [InlineData(3, true, true)]
    public void DoomOnEveryEnemyIsAnsweredForEach(int enemies, bool shroud, bool sleight)
    {
        using Fight fight = Start(enemies, shroud, sleight);

        AssertRight(fight, typeof(Deathbringer));

        fight.You.CurrentHp.ShouldBe((80 - (7 * enemies)) + (shroud ? SHROUD * enemies : 0));
        fight.Enemies.ShouldAllBe(e => e.CurrentHp == 200 - (sleight ? 2 * SLEIGHT : 0));
    }

    /// <summary>
    ///     <c>Artifact</c> stops the Doom of the first enemy, and the Weak finds it without.
    /// </summary>
    [GameFact]
    public void ADebuffThatArtifactStopsSetsOffNothing()
    {
        using Fight fight = Start(2, true, true);
        fight.Give<ArtifactPower>(fight.Enemies[0], 1);

        AssertRight(fight, typeof(Deathbringer));

        fight.You.CurrentHp.ShouldBe((80 - 14) + SHROUD);
        fight.Enemies.Select(e => e.CurrentHp).ShouldBe([200 - SLEIGHT, 200 - (2 * SLEIGHT)]);
    }

    /// <summary>
    ///     Sleight of Flesh kills the first enemy for its Doom, so it never gets Weak or attacks.
    /// </summary>
    [GameFact]
    public void AnEnemyThatTheAnswerKillsTakesNoMoreOfTheCard()
    {
        using Fight fight = Start(2, true, true);
        Creature second = fight.Enemies[1];
        Fight.SetHp(fight.Enemies[0], SLEIGHT, 40);

        AssertRight(fight, typeof(Deathbringer));

        fight.Enemies.ShouldBe([second]);
        fight.You.CurrentHp.ShouldBe(80);
        second.CurrentHp.ShouldBe(200 - (2 * SLEIGHT));
    }

    /// <summary>
    ///     The card hits for 8 first, which Buffer stops, so the answer to its Doom lands.
    /// </summary>
    [GameFact]
    public void ACardHitsBeforeItsDoomIsAnswered()
    {
        using Fight fight = Start(1, true, true);
        fight.Give<BufferPower>(fight.Enemies[0], 1);

        AssertRight(fight, typeof(HitAndDoom));

        fight.Enemies[0].CurrentHp.ShouldBe(200 - SLEIGHT);
        fight.You.CurrentHp.ShouldBe(70 + SHROUD);
    }

    [GameFact]
    public void AnEnemyThatTheCardKillsGetsNoDoomToAnswer()
    {
        using Fight fight = Start(2, true, true);
        Fight.SetHp(fight.Enemies[0], 8, 40);

        AssertRight(fight, typeof(HitAndDoom));

        fight.You.CurrentHp.ShouldBe(70);
    }

    [GameFact]
    public void ShroudAnswersOnlyTheDoomOfItsOwner()
    {
        using Fight fight = Start(1, false, false, 2);
        fight.Give<ShroudPower>(fight.Others.Single(), SHROUD);

        AssertRight(fight, typeof(Death));

        fight.Others.Single().CurrentHp.ShouldBe(70);
    }

    /// <summary>
    ///     The answer breaks the enemy's block, Hand Drill makes it Vulnerable for that, and Sleight of
    ///     Flesh answers once more.
    /// </summary>
    [GameFact]
    public void WhatAnswersTheHitOfAnAnswerIsFollowed()
    {
        using Fight fight = Start(1, false, true);
        fight.GiveRelic(typeof(HandDrill));
        fight.Enemies[0].GainBlockInternal(2);

        AssertRight(fight, typeof(Death));

        fight.Enemies[0].CurrentHp.ShouldBe((200 - (2 * SLEIGHT)) + 2);
    }

    [GameFact]
    public void AnAnswerThatStunsAnEnemyStopsItsAttack()
    {
        using Fight fight = new(typeof(TerrorEelElite));
        Fight.SetHp(fight.Enemies[0], 74, 140);
        fight.Give<SleightOfFleshPower>(fight.You, SLEIGHT);

        AssertRight(fight, typeof(Death));

        fight.You.CurrentHp.ShouldBe(80);
    }

    /// <summary>
    ///     Piercing Wail takes Strength before the power that gives it back lands. Sleight of Flesh
    ///     stuns the beast for the Strength, which rids it of the loss, so it ends with more.
    /// </summary>
    [GameFact]
    public void AnAnswerToALentPowerComesBeforeThePowerThatTakesItBack()
    {
        using Fight fight = new(typeof(CeremonialBeastBoss));
        fight.EndTurn();
        Creature beast = fight.Enemies[0];
        Fight.SetHp(beast, beast.GetPowerAmount<PlowPower>() + 3, 252);
        fight.Give<SleightOfFleshPower>(fight.You, SLEIGHT);

        AssertRight(fight, typeof(PiercingWail));
    }

    /// <summary>
    ///     Juggernaut hits for the block that Shroud gives.
    /// </summary>
    [GameFact]
    public void WhatAnswersTheBlockOfAnAnswerIsFollowed()
    {
        using Fight fight = Start(1, true, false);
        fight.Give<JuggernautPower>(fight.You, 5);

        AssertRight(fight, typeof(Death));

        fight.Enemies[0].CurrentHp.ShouldBe(195);
    }

    /// <summary>
    ///     The power writes down that it has answered the first enemy's Doom.
    /// </summary>
    [GameFact]
    public void AnAnswerThatComesOnceComesOnce()
    {
        using Fight fight = Start(3, false, false);
        fight.Give<FirstOnlyAnswer>(fight.You, 6);

        AssertRight(fight, typeof(Deathbringer));

        fight.You.CurrentHp.ShouldBe((80 - 21) + 6);
    }

    /// <summary>
    ///     The answer can't be read, draws a card that something may answer, or writes down a creature,
    ///     which the forecast has no place for. A card that sets it off has no preview, and any other card
    ///     has one.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(OpaqueAnswer))]
    [InlineData(typeof(DrawingAnswer))]
    [InlineData(typeof(NotingAnswer))]
    public void AnAnswerThatCannotBeFollowedRefusesTheCard(Type answer)
    {
        using Fight fight = Start(1, false, false);
        fight.Give(fight.You, answer, 1);

        fight.Preview(fight.Add(PileType.Hand, typeof(Inflame))).Result.ShouldNotBeNull();
        fight.Preview(fight.Add(PileType.Hand, typeof(Deathbringer))).NotPreviewed.ShouldBe("CARD.DEATHBRINGER");
    }

    /// <summary>
    ///     The card hits for your block, which Shroud has changed by then.
    /// </summary>
    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACardThatReadsWhatAnAnswerChangesIsRefused(bool shroud)
    {
        using Fight fight = Start(1, shroud, false);
        fight.You.GainBlockInternal(5);

        Comparison comparison = fight.TryPlay(fight.Add(PileType.Hand, typeof(DoomAndSlam)))!;

        comparison.Refused.ShouldBe(shroud ? ModelDb.GetId(typeof(DoomAndSlam)).ToString() : null);
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     Vital Spark gives you Tainted for each skill you play that it has tainted, in nobody's name.
    ///     Each hit on you then does 3 more.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(DefendIronclad), true, 5 - 20 - (2 * 3))]
    [InlineData(typeof(DefendIronclad), false, 5 - 20)]
    [InlineData(typeof(StrikeIronclad), false, -20)]
    public void ATaintedSkillMakesEachHitOnYouWorse(Type type, bool isTainted, int change)
    {
        using Fight fight = Start(2, false, false);
        fight.Give<VitalSparkPower>(fight.Enemies[0], 3);
        CardModel card = fight.Add(PileType.Hand, type);
        if (isTainted)
            card.AfflictInternal(ModelDb.Affliction<Tainted>().ToMutable(), 3);

        AssertRight(fight, card);

        fight.You.CurrentHp.ShouldBe(80 + change);
    }

    /// <summary>
    ///     The card gives Weak before Vital Spark answers it, which leaves Vital Spark as strong as it was.
    /// </summary>
    [GameFact]
    public void ATaintedSkillThatGivesAPowerIsAnswered()
    {
        using Fight fight = Start(2, false, false);
        fight.Give<VitalSparkPower>(fight.Enemies[0], 4);
        CardModel card = fight.Add(PileType.Hand, typeof(Deathbringer));
        card.AfflictInternal(ModelDb.Affliction<Tainted>().ToMutable(), 4);

        AssertRight(fight, card);

        fight.You.CurrentHp.ShouldBe(80 - (2 * 10));
    }

    /// <summary>
    ///     Vital Spark taints more only when it grows itself, and these cards give another power.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Deathbringer))]
    [InlineData(typeof(PiercingWail))]
    [InlineData(typeof(Inflame))]
    public void APowerThatAnswersOnlyItselfLeavesTheOthersAlone(Type card)
    {
        using Fight fight = Start(2, false, false);
        fight.Give<VitalSparkPower>(fight.Enemies[0], 3);

        AssertRight(fight, card);
    }

    /// <summary>
    ///     Countdown acts as your next turn starts, which is where the forecast ends.
    /// </summary>
    [GameFact]
    public void APowerThatWaitsForItsOwnersTurnIsForecast()
    {
        using Fight fight = Start(2, false, false);

        AssertRight(fight, typeof(Countdown));
    }

    private static Fight Start(int enemies, bool shroud, bool sleight, int players = 1)
    {
        Fight fight = new(enemies, 10, players);
        foreach (Creature enemy in fight.Enemies)
            Fight.SetHp(enemy, 200, 200);

        return fight
            .Give<ShroudPower>(fight.You, shroud ? SHROUD : 0)
            .Give<SleightOfFleshPower>(fight.You, sleight ? SLEIGHT : 0);
    }

    /// <summary>
    ///     Plays <paramref name="card"/> and the rest of the round, and fails unless the forecast was
    ///     whole and right.
    /// </summary>
    private static void AssertRight(Fight fight, Type card)
    {
        AssertRight(fight, fight.Add(PileType.Hand, card));
    }

    private static void AssertRight(Fight fight, CardModel card)
    {
        Comparison comparison = fight.TryPlay(card)!;
        comparison.Refused.ShouldBeNull();
        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldBeEmpty();
    }

    private sealed class HitAndDoom() : CardModel(1, CardType.Attack, CardRarity.Common, TargetType.AnyEnemy)
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await DamageCmd.Attack(8m).FromCard(this, cardPlay).Targeting(cardPlay.Target!).Execute(choiceContext);
            await PowerCmd.Apply<DoomPower>(choiceContext, cardPlay.Target!, 5m, Owner.Creature, this);
        }
    }

    private sealed class DoomAndSlam() : CardModel(1, CardType.Attack, CardRarity.Common, TargetType.AnyEnemy)
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await PowerCmd.Apply<DoomPower>(choiceContext, cardPlay.Target!, 5m, Owner.Creature, this);
            await DamageCmd
                .Attack(Owner.Creature.Block)
                .FromCard(this, cardPlay)
                .Targeting(cardPlay.Target!)
                .Execute(choiceContext);
        }
    }

    /// <summary>
    ///     Answers each Doom that its owner gives.
    /// </summary>
    private abstract class Answer : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override Task AfterPowerAmountChanged(
            PlayerChoiceContext choiceContext,
            PowerModel power,
            decimal amount,
            Creature? applier,
            CardModel? cardSource
        )
        {
            return applier == Owner && power is DoomPower ? To(choiceContext, power.Owner) : Task.CompletedTask;
        }

        protected abstract Task To(PlayerChoiceContext choiceContext, Creature target);

        protected Task GainBlock()
        {
            return CreatureCmd.GainBlock(Owner, Amount, ValueProp.Unpowered, null);
        }
    }

    private sealed class OpaqueAnswer : Answer
    {
        protected override Task To(PlayerChoiceContext choiceContext, Creature target)
        {
            Func<Task> block = GainBlock;
            return (Task)block.DynamicInvoke()!;
        }
    }

    private sealed class DrawingAnswer : Answer
    {
        protected override async Task To(PlayerChoiceContext choiceContext, Creature target)
        {
            await GainBlock();
            await CardPileCmd.Draw(choiceContext, 1m, Owner.Player!);
        }
    }

    private sealed class FirstOnlyAnswer : Answer
    {
        private bool hasAnswered;

        protected override Task To(PlayerChoiceContext choiceContext, Creature target)
        {
            if (hasAnswered)
                return Task.CompletedTask;

            hasAnswered = true;
            return GainBlock();
        }
    }

    private sealed class NotingAnswer : Answer
    {
        private Creature? last;

        protected override Task To(PlayerChoiceContext choiceContext, Creature target)
        {
            if (last == target)
                return Task.CompletedTask;

            last = target;
            return GainBlock();
        }
    }
}
