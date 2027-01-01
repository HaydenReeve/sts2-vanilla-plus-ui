using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Ends the turn while something answers a power that the round gives.
/// </summary>
public class PowerAnswerTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(BracingPower), typeof(FesteringPower), typeof(HeedingPower), typeof(OpaquePower), typeof(SealedPower),
        typeof(VengefulPower), typeof(WatchfulRule),
    ];

    /// <summary>
    ///     Countdown gives a random enemy Doom as your turn starts. Sleight of Flesh hits it for that, and
    ///     Shroud gives you block.
    /// </summary>
    [GameTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void CountdownSetsOffSleightOfFleshAndShroud(int enemies)
    {
        using Fight fight = new(enemies);
        GiveDoomDeck(fight);

        fight.AssertRight(80 - (10 * enemies));
        fight.You.Block.ShouldBe(4);
        fight.Enemies.Sum(e => e.CurrentHp).ShouldBe((40 * enemies) - 13);
    }

    [GameFact]
    public void ADebuffThatArtifactStopsSetsOffNothing()
    {
        using Fight fight = new();
        GiveDoomDeck(fight);
        fight.Give<ArtifactPower>(fight.Enemies[0], 1);

        fight.AssertRight(70);
        fight.You.Block.ShouldBe(0);
        fight.Enemies[0].CurrentHp.ShouldBe(40);
        fight.AssertRight(60);
        fight.You.Block.ShouldBe(4);
        fight.Enemies[0].CurrentHp.ShouldBe(27);
    }

    /// <summary>
    ///     Sleight of Flesh kills the first enemy that the poison reaches, and still hits the second.
    /// </summary>
    [GameFact]
    public void NoxiousFumesSetsOffSleightOfFleshOnEachEnemy()
    {
        using Fight fight = new(2);
        Fight.SetHp(fight.Enemies[0], 10, 40);
        fight.Give<NoxiousFumesPower>(fight.You, 2).Give<SleightOfFleshPower>(fight.You, 13);
        Creature second = fight.Enemies[1];

        fight.AssertRight(60);
        fight.Enemies.ShouldBe([second]);
        second.CurrentHp.ShouldBe(27);
    }

    /// <summary>
    ///     Neurosurge gives you Doom, and Shroud answers whoever has it.
    /// </summary>
    [GameFact]
    public void DoomOnYourselfSetsOffShroud()
    {
        using Fight fight = new();
        fight.Give<NeurosurgePower>(fight.You, 3).Give<ShroudPower>(fight.You, 4);

        fight.AssertRight(70);
        fight.You.Block.ShouldBe(4);
    }

    /// <summary>
    ///     An orb breaks the enemy's block, Hand Drill makes the enemy Vulnerable for that, and Sleight of
    ///     Flesh hits it. The next turn's hits find it without block.
    /// </summary>
    [GameFact]
    public void APowerGivenForAHitIsAnswered()
    {
        using Fight fight = new();
        fight.Enemies[0].GainBlockInternal(2);
        fight.AddOrb(typeof(LightningOrb), 1).GiveRelic(typeof(HandDrill)).Give<SleightOfFleshPower>(fight.You, 13);

        fight.AssertRight(70);
        fight.Enemies[0].CurrentHp.ShouldBe(40 - 1 - 13);
    }

    /// <summary>
    ///     The bag gives its power on the first turn of a fight only.
    /// </summary>
    [GameFact]
    public void ARelicForTheFirstTurnSetsOffNothingOnTheNext()
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(BagOfMarbles)).Give<SleightOfFleshPower>(fight.You, 13);

        fight.AssertRight(70);
        fight.Enemies[0].CurrentHp.ShouldBe(40);
    }

    /// <summary>
    ///     The answer starts with 6 block for itself. Flex takes its Strength back as your turn ends,
    ///     which blocks 6 more of the attack for 15.
    /// </summary>
    [GameFact]
    public void ALentPowerThatGoesBackIsAnswered()
    {
        using Fight fight = new(1, 15);
        fight.Give<FlexPotionPower>(fight.You, 3).Give<HeedingPower>(fight.You, 6);

        fight.AssertRight(80 - (15 - 12));
    }

    /// <summary>
    ///     Concoct leaves an enemy as your turn ends, before its attack could poison you.
    /// </summary>
    [GameFact]
    public void APowerThatHasLeftGivesNothingForAHit()
    {
        using Fight fight = new();
        fight.Give<ConcoctPower>(fight.Enemies[0], 3).Give<SleightOfFleshPower>(fight.You, 13);

        fight.AssertRight(70);
        fight.You.HasPower<PoisonPower>().ShouldBeFalse();
    }

    /// <summary>
    ///     The enemy makes you Weak and then attacks for 10, and the answer blocks 6 of it.
    /// </summary>
    [GameTheory]
    [InlineData(0, 76)]
    [InlineData(1, 70)]
    public void ADebuffFromAnEnemysMoveIsAnsweredBeforeItsAttack(int artifacts, int hp)
    {
        using Fight fight = new();
        fight.Give<BracingPower>(fight.You, 6).Give<ArtifactPower>(fight.You, artifacts);
        Weaken(fight);

        fight.AssertRight(hp);
    }

    /// <summary>
    ///     The trace can follow neither answer. One makes the delegate that it runs, the other keeps it in a
    ///     static field. Both show that it only gives block, which leaves the enemy alone.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(OpaquePower))]
    [InlineData(typeof(SealedPower))]
    public void AnAnswerThatCannotBeReadMarksWhomItMayReach(Type power)
    {
        using Fight fight = new();
        fight.Give(fight.You, power, 1);
        fight.Forecast()!.Creatures.Values.ShouldAllBe(c => c.NotPreviewed.Count == 0);
        Weaken(fight);

        ForecastResult result = fight.Forecast()!;

        result.For(CreatureMap.IdOf(fight.You)).NotPreviewed.Count.ShouldBe(1);
        result.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed.ShouldBeEmpty();
    }

    [GameFact]
    public void AMonstersCodeMayReachAnyone()
    {
        EffectReach.Of(typeof(SoulNexus), UnreadEffects.Acting).ShouldBe(Reach.All);
    }

    /// <summary>
    ///     The game would never finish this round.
    /// </summary>
    [GameFact]
    public void AnAnswerThatNeverEndsHasNoForecast()
    {
        using Fight fight = new();
        fight.Give<FesteringPower>(fight.You, 1);
        Weaken(fight);

        fight.Forecast().ShouldBeNull();
    }

    private static void GiveDoomDeck(Fight fight)
    {
        fight
            .Give<CountdownPower>(fight.You, 6)
            .Give<SleightOfFleshPower>(fight.You, 13)
            .Give<ShroudPower>(fight.You, 4);
    }

    /// <summary>
    ///     Makes the first enemy give you Weak before it attacks for 10.
    /// </summary>
    private static void Weaken(Fight fight)
    {
        MonsterModel monster = fight.Enemies[0].Monster!;
        monster.SetMoveImmediate(
            new MoveState(
                "WEAKEN",
                async targets =>
                {
                    await PowerCmd.Apply<WeakPower>(
                        new ThrowingPlayerChoiceContext(),
                        targets,
                        1m,
                        monster.Creature,
                        null
                    );
                    await DamageCmd.Attack(10m).FromMonster(monster).Execute(null);
                },
                new DebuffIntent(),
                new SingleAttackIntent(10)
            ) { FollowUpStateId = monster.NextMove.Id },
            true
        );
    }

    /// <summary>
    ///     The enemy's own attack kills it on your Thorns. Its power then makes whoever attacked last
    ///     Vulnerable, which was you until that attack.
    /// </summary>
    [GameFact]
    public void APowerOnWhoeverAttackedLastLeavesTheNumberInDoubt()
    {
        using Fight fight = new(2, rule: typeof(WatchfulRule));
        _ = fight.Give<ThornsPower>(fight.You, 5);
        Fight.SetHp(fight.Enemies[0], 5, 40);
        _ = fight.Give<VengefulPower>(fight.Enemies[0], 2);
        WatchfulRule.LastAttacker = fight.You;

        ForecastResult forecast = fight.Forecast()!;

        _ = fight.EndTurn();
        WatchfulRule.LastAttacker = null;
        fight.You.CurrentHp.ShouldBe(60);
        forecast.For(CreatureMap.IdOf(fight.You)).NotPreviewed.ShouldNotBeEmpty();
    }

    /// <summary>
    ///     Keeps whoever attacked last.
    /// </summary>
    private sealed class WatchfulRule : ModifierModel
    {
        public static Creature? LastAttacker { get; set; }

        public override Task BeforeAttack(AttackCommand command)
        {
            LastAttacker = command.Attacker;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    ///     Makes whoever attacked last Vulnerable as its owner dies.
    /// </summary>
    private sealed class VengefulPower : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override async Task AfterDeath(
            PlayerChoiceContext choiceContext,
            Creature creature,
            CardModel? source,
            bool wasRemovalPrevented,
            float deathAnimLength
        )
        {
            if (creature == Owner && WatchfulRule.LastAttacker is { } last)
                _ = await PowerCmd.Apply<VulnerablePower>(choiceContext, last, Amount, Owner, null);
        }
    }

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
            return power.Owner == Owner && applier != Owner && power.GetTypeForAmount(amount) == PowerType.Debuff
                ? To(choiceContext, applier)
                : Task.CompletedTask;
        }

        protected abstract Task To(PlayerChoiceContext choiceContext, Creature? applier);
    }

    private sealed class BracingPower : Answer
    {
        protected override Task To(PlayerChoiceContext choiceContext, Creature? applier)
        {
            return CreatureCmd.GainBlock(Owner, Amount, ValueProp.Unpowered, null);
        }
    }

    private sealed class FesteringPower : Answer
    {
        protected override Task To(PlayerChoiceContext choiceContext, Creature? applier)
        {
            return PowerCmd.Apply<FrailPower>(choiceContext, Owner, Amount, applier, null);
        }
    }

    /// <summary>Answers whatever a creature gives.</summary>
    private sealed class HeedingPower : PowerModel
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
            return applier is null
                ? Task.CompletedTask
                : CreatureCmd.GainBlock(Owner, Amount, ValueProp.Unpowered, null);
        }
    }

    private sealed class SealedPower : Answer
    {
        protected override Task To(PlayerChoiceContext choiceContext, Creature? applier)
        {
            Func<Task> block = () => CreatureCmd.GainBlock(Owner, Amount, ValueProp.Unpowered, null);
            return (Task)block.DynamicInvoke()!;
        }
    }

    private sealed class OpaquePower : Answer
    {
        private static readonly Func<PowerModel, Task> block = p =>
            CreatureCmd.GainBlock(p.Owner, p.Amount, ValueProp.Unpowered, null);

        protected override Task To(PlayerChoiceContext choiceContext, Creature? applier)
        {
            return (Task)block.DynamicInvoke(this)!;
        }
    }
}
