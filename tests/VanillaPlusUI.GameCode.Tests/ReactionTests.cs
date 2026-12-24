using System;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.ValueProps;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Fights where something before an enemy's action changes what that enemy does.
/// </summary>
public class ReactionTests
{
    [GameFact]
    public void PoisonStunsAnEelThatFallsBelowItsShriek()
    {
        using Fight fight = new(typeof(TerrorEelElite));
        Fight.SetHp(fight.Enemies[0], 74, 140);
        fight.Give<PoisonPower>(fight.Enemies[0], 5);

        AssertRight(fight, 80);
    }

    [GameFact]
    public void PoisonStunsABeastThatFallsBelowItsPlow()
    {
        using Fight fight = new(typeof(CeremonialBeastBoss));
        fight.EndTurn();
        Creature beast = fight.Enemies[0];
        Fight.SetHp(beast, beast.GetPowerAmount<PlowPower>() + 3, 252);
        fight.Give<PoisonPower>(beast, 5);

        AssertRight(fight, fight.You.CurrentHp);
    }

    [GameFact]
    public void AnOrbStunsATunnelerThatLosesItsBlock()
    {
        using Fight fight = new(typeof(TunnelerWeak));
        while (!fight.Enemies.Any(e => e.HasPower<BurrowedPower>()))
            fight.EndTurn();

        fight.Enemies[0].LoseBlockInternal(fight.Enemies[0].Block - 2);
        fight.AddOrb(typeof(LightningOrb), 1);

        AssertRight(fight, fight.You.CurrentHp);
    }

    [GameFact]
    public void ASlugStopsToEatOneThatPoisonKills()
    {
        using Fight fight = new(typeof(CorpseSlugsWeak));
        Fight.SetHp(fight.Enemies[0], 3, 25);
        fight.Give<PoisonPower>(fight.Enemies[0], 4);

        AssertRight(fight, 80);
    }

    /// <summary>
    ///     Its Strength goes up by 6, and you turn to face it, so the hit loses its bonus from behind.
    /// </summary>
    [GameTheory]
    [InlineData(0)]
    [InlineData(1)]
    public void ACrabHitsHarderOnceTheOtherIsDead(int dead)
    {
        using Fight fight = new(typeof(KaiserCrabBoss));
        fight.EndTurn();
        Fight.SetHp(fight.You, 70, 80);
        Fight.SetHp(fight.Enemies[dead], 3, 200);
        fight.Give<PoisonPower>(fight.Enemies[dead], 5);
        int damage = fight.Enemies[1 - dead].Monster!
            .NextMove.Intents.OfType<AttackIntent>()
            .Sum(i => (int)i.DamageCalc!() * i.Repeats);

        AssertRight(fight, 70 - damage - 6);
    }

    [GameFact]
    public void TheQueenGainsNoBlockOnceHerAmalgamIsDead()
    {
        using Fight fight = new(typeof(QueenBoss));
        fight.EndTurn();

        while (!fight.Enemies[1].Monster!.NextMove.Intents.OfType<DefendIntent>().Any())
        {
            Fight.SetHp(fight.You, 80, 80);
            fight.EndTurn();
        }

        fight.GiveRelic(typeof(MercuryHourglass));
        Fight.SetHp(fight.You, 80, 80);
        Fight.SetHp(fight.Enemies[0], 3, 200);
        fight.Give<PoisonPower>(fight.Enemies[0], 5);

        AssertRight(fight, 80);
    }

    /// <summary>
    ///     Mercury Hourglass deals 3 damage as your next turn starts, and the Nibbit has 5 block by then.
    /// </summary>
    [GameFact]
    public void ADefendMoveBlocksWhatComesAfterIt()
    {
        using Fight fight = new(typeof(NibbitsWeak));
        Creature nibbit = fight.Enemies[0];
        while (!nibbit.Monster!.NextMove.Intents.OfType<DefendIntent>().Any())
            fight.EndTurn();

        fight.GiveRelic(typeof(MercuryHourglass));
        int hp = nibbit.CurrentHp;

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(hp, nibbit.CurrentHp);
    }

    /// <summary>
    ///     Nobody can tell a random amount of block, and it only matters when something hits the enemy
    ///     later in the round. An enemy whose move can't be read at all still shows that it defends.
    /// </summary>
    [GameTheory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void UnknownBlockMarksAnEnemyOnlyOnceSomethingHitsIt(bool isReadable, bool isHit)
    {
        using Fight fight = new();
        Creature enemy = fight.Enemies[0];
        Func<Task> also = () => Task.CompletedTask;
        MoveState move = new(
            "DEFEND",
            async _ =>
            {
                await CreatureCmd.GainBlock(enemy, (Environment.TickCount % 5) + 1, ValueProp.Move, null);
                if (!isReadable)
                    await (Task)also.DynamicInvoke()!;
            },
            new DefendIntent()
        ) { FollowUpStateId = enemy.Monster!.NextMove.Id };
        enemy.Monster.SetMoveImmediate(move);
        if (isHit)
            fight.GiveRelic(typeof(MercuryHourglass));

        Assert.Equal(isHit ? ["MONSTER.MOCK_ATTACK_MONSTER"] : [], fight.Play().Unread);
    }

    /// <summary>
    ///     Undying Sigil halves the attack of an enemy whose HP is no more than its Doom, which this one's
    ///     only is once something has hit it.
    /// </summary>
    [GameTheory]
    [InlineData("orb", 1, 74)]
    [InlineData("Poison", 1, 74)]
    [InlineData("Thorns", 3, 56)]
    public void UndyingSigilFollowsAnEnemyIntoItsDoom(string cause, int hits, int hp)
    {
        using Fight fight = new(1, 12);
        Creature enemy = fight.Enemies[0];
        Fight.SetHp(enemy, 11, 40);
        fight.GiveRelic(typeof(UndyingSigil)).Give<DoomPower>(enemy, 8).Attack(enemy, 12, hits);
        if (cause == "orb")
            fight.AddOrb(typeof(GlassOrb), 1);
        else if (cause == "Poison")
            fight.Give<PoisonPower>(enemy, 4);
        else
            fight.Give<ThornsPower>(fight.You, 3);

        AssertRight(fight, hp);
    }

    /// <summary>
    ///     Its 10 block takes what Loop adds as your next turn starts.
    /// </summary>
    [GameFact]
    public void AnEnemysOwnBlockTakesTheHitsOfLoop()
    {
        using Fight fight = new(typeof(PunchConstructNormal));
        fight.AddOrb(typeof(LightningOrb), 1).Give<FocusPower>(fight.You, 2).Give<LoopPower>(fight.You, 2);

        AssertRight(fight, 80);
        Assert.Equal(0, fight.Enemies[0].Block);
    }

    /// <summary>
    ///     The game answers for you before it answers for the Osty that stood in for you.
    /// </summary>
    [GameFact]
    public void FlameBarrierAnswersBeforeNecroMastery()
    {
        using Fight fight = new();
        fight.SummonOsty(20).Give<FlameBarrierPower>(fight.You, 3).Give<NecroMasteryPower>(fight.You, 1);

        Assert.Empty(fight.Play().Differences);
        Assert.Equal(40 - 3 - 10, fight.Enemies[0].CurrentHp);
    }

    /// <summary>
    ///     Demon Tongue heals the first loss of your own turn only, and is ready again on the next one.
    /// </summary>
    [GameFact]
    public void DemonTongueHealsTheFirstLossOfEachOfYourTurns()
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(DemonTongue));
        Fight.SetHp(fight.You, 70, 80);
        fight.Give<ConstrictPower>(fight.You, 4).Give<DemisePower>(fight.You, 3).Give<CrimsonMantlePower>(fight.You, 1);

        AssertRight(fight, 57);
    }

    [GameTheory]
    [InlineData(typeof(StrengthPower), 5, 65)]
    [InlineData(typeof(WeakPower), 5, 73)]
    public void AnAttackKeepsItsPowersWhenThornsKillTheAttacker(Type power, int amount, int hp)
    {
        using Fight fight = new(2, 10, 2);
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.Give(fight.Enemies[0], power, amount).Give<ThornsPower>(fight.You, 3);

        AssertRight(fight, hp - 10);
        Assert.Equal(hp - 10, fight.Others.Single().CurrentHp);
    }

    private static void AssertRight(Fight fight, int hp)
    {
        Comparison comparison = fight.Play();
        Assert.Empty(comparison.Differences);
        Assert.Empty(comparison.Unread);
        Assert.Equal(hp, fight.You.CurrentHp);
    }
}
