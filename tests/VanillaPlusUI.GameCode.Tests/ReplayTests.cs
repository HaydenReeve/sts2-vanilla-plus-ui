using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using Shouldly;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Ends turns in which a power from another mod plays one of the turn's attacks again.
/// </summary>
public class ReplayTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; }
        = [typeof(AgainPower), typeof(OnceMorePower), typeof(ChargesPower)];

    /// <summary>
    ///     A single attack is the one that comes back, with the block and the powers that come with it,
    ///     and with Strength, Vulnerable, and Thorns as they are by then.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad), 1)]
    [InlineData(typeof(Peck), 1)]
    [InlineData(typeof(DaggerSpray), 2)]
    [InlineData(typeof(IronWave), 1)]
    [InlineData(typeof(Bash), 1)]
    [InlineData(typeof(Backstab), 1)]
    [InlineData(typeof(Rampage), 1)]
    [InlineData(typeof(Thunderclap), 2)]
    public void TheOnlyAttackComesBack(Type attack, int enemies)
    {
        using Fight fight = new(enemies);
        fight.Give<AgainPower>(fight.You, 1).Give<StrengthPower>(fight.You, 2).Give<ThornsPower>(fight.Enemies[0], 1);
        CardModel card = fight.Add(PileType.Hand, attack);
        fight.PlayNow(card, fight.TargetFor(card));

        fight.AssertRight();
    }

    /// <summary>
    ///     The game aims the attack by chance, so each enemy may take it.
    /// </summary>
    [GameFact]
    public void AnyEnemyMayTakeAnAttackThatIsAimed()
    {
        using Fight fight = new(3);
        fight.Give<AgainPower>(fight.You, 1).Give<VulnerablePower>(fight.Enemies[1], 1);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);

        ForecastResult result = fight.Forecast().ShouldNotBeNull();

        fight
            .Enemies.Select(e => string.Join(' ', result.For(CreatureMap.IdOf(e)).Outcomes.Select(o => o.Hp).Order()))
            .ShouldBe(["28 34", "31 40", "34 40"]);
        fight.AssertRight();
    }

    /// <summary>
    ///     What comes before the attack in the same step counts, and so does what the attack sets off.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(PlatingPower), 4, typeof(IronWave))]
    [InlineData(typeof(RagePower), 3, typeof(IronWave))]
    [InlineData(typeof(JuggernautPower), 5, typeof(IronWave))]
    [InlineData(typeof(FeelNoPainPower), 3, typeof(Backstab))]
    public void YourOtherPowersStillAct(Type power, int amount, Type attack)
    {
        using Fight fight = new();
        fight.Give(fight.You, power, amount).Give<AgainPower>(fight.You, 1);
        fight.PlayNow(fight.Add(PileType.Hand, attack), fight.Enemies[0]);

        fight.AssertRight();
    }

    /// <summary>
    ///     An attack that kills the last enemy ends the fight, and nothing comes after it.
    /// </summary>
    [GameFact]
    public void TheAttackMayWinTheFight()
    {
        using Fight fight = new();
        fight.Give<AgainPower>(fight.You, 1);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);
        Fight.SetHp(fight.Enemies[0], 5, 40);

        ForecastResult result = fight.Forecast().ShouldNotBeNull();

        result.For(CreatureMap.IdOf(fight.Enemies[0])).Likeliest.Hp.ShouldBe(0);
        result.For(CreatureMap.IdOf(fight.You)).Likeliest.Hp.ShouldBe(80);
        fight.AssertRight();
    }

    [GameFact]
    public void NothingComesBackBeforeTheFirstAttack()
    {
        using Fight fight = new();
        fight.Give<AgainPower>(fight.You, 1);

        fight.AssertRight();
    }

    /// <summary>
    ///     The attack doesn't come back where the game refuses to play it.
    /// </summary>
    [GameFact]
    public void ACardThatCannotBePlayedKeepsItsMark()
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(VelvetChoker)).Give<AgainPower>(fight.You, 1);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);
        for (int i = 0; i < 5; i++)
            fight.PlayNow(fight.Add(PileType.Hand, typeof(DefendIronclad)), null);

        fight.Play().Unread.ShouldNotBeEmpty();
    }

    /// <summary>
    ///     An attack that costs X goes by the energy that you have left.
    /// </summary>
    [GameFact]
    public void AnAttackThatCostsXGoesByWhatIsLeft()
    {
        using Fight fight = new();
        Fight.SetHp(fight.Enemies[0], 100, 100);
        fight.Give<AgainPower>(fight.You, 1);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(Whirlwind)), null);
        fight.Me.PlayerCombatState!.Energy = 3;

        ForecastResult result = fight.Forecast().ShouldNotBeNull();

        result.For(CreatureMap.IdOf(fight.Enemies[0])).Likeliest.Hp.ShouldBe(100 - (13 * 5));
        fight.AssertRight();
    }

    /// <summary>
    ///     Another power can change the energy for such an attack before it comes back.
    /// </summary>
    [GameFact]
    public void AnAttackThatCostsXKeepsItsMarkBesideAnEnergyGain()
    {
        using Fight fight = new();
        Fight.SetHp(fight.Enemies[0], 100, 100);
        fight.Give<ChargesPower>(fight.You, 2).Give<AgainPower>(fight.You, 1);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(Whirlwind)), null);

        Comparison comparison = fight.Play();

        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldNotBeEmpty();
    }

    /// <summary>
    ///     Two of these powers each play an attack, and the second finds a fight that the first has changed.
    /// </summary>
    [GameFact]
    public void ASecondAttackThatComesBackKeepsItsMark()
    {
        using Fight fight = new();
        fight.Give<AgainPower>(fight.You, 1).Give<OnceMorePower>(fight.You, 1);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);

        fight.Play().Unread.ShouldNotBeEmpty();
    }

    /// <summary>
    ///     Chance picks one of the attacks, and one that you played twice is twice as likely.
    /// </summary>
    [GameFact]
    public void AnyAttackOfTheTurnMayComeBack()
    {
        using Fight fight = new();
        fight.Give<AgainPower>(fight.You, 1);
        CardModel strike = fight.Add(PileType.Hand, typeof(StrikeIronclad));
        fight.PlayNow(strike, fight.Enemies[0]);
        PileType.Discard.GetPile(fight.Me).RemoveInternal(strike);
        PileType.Hand.GetPile(fight.Me).AddInternal(strike);
        fight.PlayNow(strike, fight.Enemies[0]);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(Bludgeon)), fight.Enemies[0]);
        Fight.SetHp(fight.Enemies[0], 40, 40);

        ForecastResult result = fight.Forecast().ShouldNotBeNull();

        result
            .For(CreatureMap.IdOf(fight.Enemies[0]))
            .Outcomes.Select(o => (o.Hp, Math.Round(o.Chance, 3)))
            .ShouldBe([(34, 0.667), (8, 0.333)]);
        fight.AssertRight();
    }

    /// <summary>
    ///     The forecast only goes through so many ways that the round can turn out.
    /// </summary>
    [GameTheory]
    [InlineData(8, 3, false)]
    [InlineData(9, 3, true)]
    public void TooManyWaysKeepTheirMark(int attacks, int enemies, bool isMarked)
    {
        using Fight fight = new(enemies);
        fight.Give<AgainPower>(fight.You, 1);
        foreach (Creature enemy in fight.Enemies)
            Fight.SetHp(enemy, 400, 400);

        for (int i = 0; i < attacks; i++)
            fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);

        Comparison comparison = fight.Play();

        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.Count.ShouldBe(isMarked ? 1 : 0);
    }

    /// <summary>
    ///     A card in your hand would change which attack comes back, so its preview says that it can't
    ///     tell.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad), true)]
    [InlineData(typeof(DefendIronclad), false)]
    public void ThePreviewOfACardKeepsItsMark(Type card, bool isAttack)
    {
        using Fight fight = new();
        fight.Give<AgainPower>(fight.You, 1);
        if (!isAttack)
            fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);

        CardModel held = fight.Add(PileType.Hand, card);

        fight.Play(held, fight.TargetFor(held)).Unread.ShouldNotBeEmpty();
    }

    /// <summary>
    ///     Plays one of the attacks that its owner has played this turn again as their turn ends.
    /// </summary>
    internal abstract class PlaysAgain : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        protected override object InitInternalData()
        {
            return new Data();
        }

        public override Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            Data data = GetInternalData<Data>();
            if (cardPlay.Card.Owner.Creature == Owner
                && !data.IsPlaying
                && cardPlay.IsFirstInSeries
                && cardPlay.Card.Type == CardType.Attack)
                data.Played.Add(cardPlay.Card);

            return Task.CompletedTask;
        }

        public override async Task BeforeSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (!participants.Contains(Owner)
                || Owner.Player is not
                    { } player)
                return;

            Data data = GetInternalData<Data>();
            List<CardModel> played = data.Played.Where(c => c.IsInCombat && c.Owner == player).ToList();
            data.Played.Clear();
            if (played.Count == 0)
                return;

            CardModel again = played.StableShuffle(player.RunState.Rng.Niche).First();
            Flash();
            data.IsPlaying = true;

            try
            {
                await CardCmd.AutoPlay(choiceContext, again, null);
            }
            finally
            {
                data.IsPlaying = false;
            }
        }

        private sealed class Data
        {
            public readonly List<CardModel> Played = [];
            public bool IsPlaying;
        }
    }

    /// <summary>
    ///     Gives energy just before the turn ends.
    /// </summary>
    internal sealed class ChargesPower : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override Task BeforeSideTurnEndEarly(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            return Owner.Player is
                { } player
                ? PlayerCmd.GainEnergy(Amount, player)
                : Task.CompletedTask;
        }
    }

    internal sealed class AgainPower : PlaysAgain;

    internal sealed class OnceMorePower : PlaysAgain;
}
