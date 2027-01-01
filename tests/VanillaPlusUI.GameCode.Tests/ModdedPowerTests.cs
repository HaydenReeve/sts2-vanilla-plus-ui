using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Fights;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds and cards with powers, cards, and orbs from another mod.
/// </summary>
public class ModdedPowerTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(BruisedPower), typeof(CountedPower), typeof(BruisingBlow), typeof(CountingBlow), typeof(SappedPower),
        typeof(Flicker), typeof(EmberOrb), typeof(StormOrb), typeof(RecoilPower), typeof(ZealPower),
        typeof(KeepsakePower), typeof(RancourPower), typeof(RevenantPower),
        typeof(StirredPower),
    ];

    /// <summary>
    ///     The Strength changes only the enemy's next attacks.
    /// </summary>
    [GameFact]
    public void StrengthForTheNextTurnLeavesNoMark()
    {
        using Fight fight = new(2);
        fight.Give<ZealPower>(fight.Enemies[0], 2);

        fight.AssertRight();

        fight.Enemies[0].GetPowerAmount<StrengthPower>().ShouldBe(2);
    }

    /// <summary>
    ///     One orb only stores up its evoke as the turn ends, so nobody is in doubt. The other hits the
    ///     enemies then, and one that dies attacks nobody, so everyone is.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(EmberOrb), false)]
    [InlineData(typeof(StormOrb), true)]
    public void AModsOrbMarksWhomItCanChange(Type orb, bool isInDoubt)
    {
        using Fight fight = new(2, playerCount: 2);
        fight.AddOrb(orb, 3);
        IEnumerable<Creature> reached = isInDoubt ? fight.You.CombatState!.Creatures : [];

        fight
            .Forecast()!
            .Creatures.Where(c => c.Value.NotPreviewed.Count > 0)
            .Select(c => c.Key)
            .ShouldBe(reached.Select(CreatureMap.IdOf), true);
        fight.Play().Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     The card plays itself when it is drawn, and hits an enemy at random through reflection. Everyone
    ///     is in doubt once Centennial Puzzle may draw it, because an enemy that it kills never hits the
    ///     other player. The next hand comes after the forecast's end.
    /// </summary>
    [GameTheory]
    [InlineData((int)PileType.Draw, false, false)]
    [InlineData((int)PileType.Draw, true, true)]
    [InlineData((int)PileType.Discard, true, true)]
    [InlineData((int)PileType.Exhaust, true, false)]
    public void ACardThatPlaysItselfWhenDrawnMarksEveryone(int pile, bool draws, bool isInDoubt)
    {
        using Fight fight = new(2, playerCount: 2);
        fight.Add((PileType)pile, typeof(Flicker));
        if (draws)
            fight.GiveRelic(typeof(CentennialPuzzle));

        ForecastResult forecast = fight.Forecast()!;

        forecast.Creatures.Values.ShouldAllBe(c => c.NotPreviewed.Count > 0 == isInDoubt);
    }

    /// <summary>
    ///     Everyone in the fight has a say in whether a card is Ethereal, which only matters to those who
    ///     do something when it exhausts.
    /// </summary>
    [GameFact]
    public void MoreCardsInHandNeedNoMoreCounts()
    {
        using Fight fight = new();
        using Calls listens = new(typeof(CombatState), nameof(CombatState.IterateHookListeners));
        int few = CountsWith(1);
        few.ShouldBePositive();
        CountsWith(9).ShouldBe(few);

        int CountsWith(int cards)
        {
            while (PileType.Hand.GetPile(fight.Me).Cards.Count < cards)
                fight.Add(PileType.Hand, typeof(StrikeIronclad));

            fight.Forecast();
            listens.Made = 0;
            fight.Forecast();
            return listens.Made;
        }
    }

    /// <summary>
    ///     A start of a forecast has no time limit, so its work can't go up with every pair of cards. It
    ///     counts who listens in the fight, because each count of the draws goes through everyone. A
    ///     forecast that has waited for too long starts without what is kept.
    /// </summary>
    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void MoreCardsThatPlayThemselvesNeedNoMoreCounts(bool hasWaited)
    {
        using Fight fight = new();
        IRunState run = fight.Me.RunState;
        ICombatState combat = fight.You.CombatState!;
        using Calls listens = new(typeof(CombatState), nameof(CombatState.IterateHookListeners));
        int few = CountsWith(2);
        few.ShouldBePositive();
        CountsWith(40).ShouldBe(few);

        int CountsWith(int cards)
        {
            while (PileType.Draw.GetPile(fight.Me).Cards.Count < cards)
                fight.Add(PileType.Draw, typeof(Flicker));

            fight.Forecast();
            KnownAnswers.EndMoment();
            listens.Made = 0;
            if (hasWaited)
                Start();
            else
                KnownAnswers.TryWith(Start).ShouldBeTrue();

            return listens.Made;
        }

        // Debug builds go through the cards themselves around any other start.
        void Start()
        {
            ForecastService.Start(run, combat, null, null, []);
        }
    }

    /// <summary>
    ///     The power takes HP as the enemy's turn starts and gives it back as that ends, but no more than
    ///     it took. Nobody can say how much that is. The enemy therefore stays in doubt. You don't.
    /// </summary>
    [GameTheory]
    [InlineData(5, 70)]
    [InlineData(40, 80)]
    public void APowerThatHurtsAnEnemyBeforeItsMoveIsForecast(int amount, int left)
    {
        using Fight fight = new();
        fight.Give<SappedPower>(fight.Enemies[0], amount);

        ForecastResult forecast = fight.Forecast()!;

        CreatureForecast you = forecast.For(CreatureMap.IdOf(fight.You));
        (you.Likeliest.Hp, you.NotPreviewed.Count).ShouldBe((left, 0));
        forecast.For(CreatureMap.IdOf(fight.Enemies[0])).NeverActs.ShouldBe(amount == 40);
        fight.EndTurn();
        fight.You.CurrentHp.ShouldBe(left);
    }

    /// <summary>
    ///     Doom kills the enemy as its turn ends, when no hit is left to meet the block. Poison kills it
    ///     before the other enemy attacks. The game lets nobody who has died deal damage, unless they are
    ///     brought back first.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(KeepsakePower), typeof(DoomPower), 60)]
    [InlineData(typeof(KeepsakePower), typeof(PoisonPower), 74)]
    [InlineData(typeof(RancourPower), typeof(PoisonPower), 70)]
    [InlineData(typeof(RevenantPower), typeof(PoisonPower), 56)]
    public void WhatADeathBringsIsForecast(Type answer, Type killer, int left)
    {
        using Fight fight = new(2);
        fight.Give(fight.Enemies[0], answer, 4);
        fight.Give(fight.Enemies[0], killer, 999);

        CreatureForecast you = fight.Forecast()!.For(CreatureMap.IdOf(fight.You));
        Comparison comparison = fight.Play();

        you.NotPreviewed.ShouldBeEmpty();
        comparison.Differences.ShouldBeEmpty();
        fight.You.CurrentHp.ShouldBe(left);
    }

    /// <summary>
    ///     Your Strength adds to what a card of yours deals, and the command names only the card.
    /// </summary>
    [GameFact]
    public void DamageFromACardAloneIsMarked()
    {
        using Fight fight = new();
        fight.Give<StrengthPower>(fight.You, 3);
        fight.Give<RecoilPower>(fight.Enemies[0], 4);
        fight.Enemies[0].GetPower<RecoilPower>()!.Card = fight.Add(PileType.Draw, typeof(StrikeIronclad));

        ForecastResult forecast = fight.Forecast()!;

        fight.EndTurn();
        fight.Enemies[0].CurrentHp.ShouldBe(33);
        forecast.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed.ShouldNotBeEmpty();
    }

    /// <summary>
    ///     The power writes down the first hit. Its Block stops the second, and every hit after that finds
    ///     the same as the one before it. The forecast then follows the power's code once for them all.
    /// </summary>
    [GameFact]
    public void MoreHitsAfterANoteFollowNoMoreCode()
    {
        using Calls follows = new(typeof(CodeTracer), nameof(CodeTracer.Trace));
        int few = FollowsWith(3);
        few.ShouldBePositive();
        FollowsWith(12).ShouldBe(few);

        int FollowsWith(int hits)
        {
            using Fight fight = new();
            fight.Attack(fight.Enemies[0], 1, hits).Give<StirredPower>(fight.You, 1);
            fight.Forecast();
            KnownAnswers.EndMoment();
            follows.Made = 0;
            ForecastResult? result = null;
            KnownAnswers
                .TryWith(() => result = ForecastService.TryForecast(TimeSpan.FromSeconds(30)))
                .ShouldBeTrue();
            result!.For(CreatureMap.IdOf(fight.You)).Likeliest.Hp.ShouldBe(fight.You.CurrentHp - hits + 1);
            return follows.Made;
        }
    }

    [GameTheory]
    [InlineData(0, 32)]
    [InlineData(3, 29)]
    public void AHitCountsWhatTheCardHasAdded(int held, int left)
    {
        using Fight fight = new();
        Fight.SetHp(fight.Enemies[0], 40, 40);
        fight.Give<BruisedPower>(fight.Enemies[0], held);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, typeof(BruisingBlow)), fight.Enemies[0]);

        Assert.Null(comparison.Refused);
        Assert.Empty(comparison.Differences);
        Assert.Equal(left, fight.Enemies[0].CurrentHp);
    }

    /// <summary>
    ///     A copy of this power would run the mod's own code.
    /// </summary>
    [GameTheory]
    [InlineData(0, false)]
    [InlineData(3, true)]
    public void AddingToAPowerThatCannotBeCopiedHasNoPreview(int held, bool isRefused)
    {
        using Fight fight = new();
        fight.Give<CountedPower>(fight.Enemies[0], held);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, typeof(CountingBlow)), fight.Enemies[0]);

        Assert.Equal(isRefused, comparison.Refused is not null);
        Assert.Empty(comparison.Differences);
    }

    /// <summary>
    ///     Adds its amount to every attack its owner takes.
    /// </summary>
    private abstract class Bruise : PowerModel
    {
        public override PowerType Type => PowerType.Debuff;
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
            return target == Owner && props.IsPoweredAttack() ? Amount : 0m;
        }
    }

    private sealed class EmberOrb : OrbModel
    {
        private decimal stored = 2m;

        public override decimal PassiveVal => ModifyOrbValue(2m);
        public override decimal EvokeVal => stored;
        public override Color DarkenedColor => Colors.Black;

        public override Task BeforeTurnEndOrbTrigger(PlayerChoiceContext choiceContext)
        {
            return TriggerPassive(choiceContext, null);
        }

        public override Task Passive(PlayerChoiceContext choiceContext, Creature? target)
        {
            stored += PassiveVal;
            ActivatePassive();
            return Task.CompletedTask;
        }
    }

    private sealed class StormOrb : OrbModel
    {
        public override decimal PassiveVal => ModifyOrbValue(2m);
        public override decimal EvokeVal => ModifyOrbValue(5m);
        public override Color DarkenedColor => Colors.Black;

        public override Task BeforeTurnEndOrbTrigger(PlayerChoiceContext choiceContext)
        {
            return TriggerPassive(choiceContext, null);
        }

        public override async Task Passive(PlayerChoiceContext choiceContext, Creature? target)
        {
            await CreatureCmd.Damage(
                choiceContext,
                CombatState.HittableEnemies,
                PassiveVal,
                ValueProp.Unpowered,
                Owner.Creature
            );
        }
    }

    /// <summary>Plays itself the moment it is drawn.</summary>
    internal sealed class Flicker() : CardModel(1, CardType.Attack, CardRarity.Common, TargetType.RandomEnemy)
    {
        private static readonly MethodInfo[] damage = typeof(CreatureCmd)
            .GetMethods()
            .Where(m => m.Name == nameof(CreatureCmd.Damage))
            .ToArray();

        public override async Task AfterCardDrawn(PlayerChoiceContext choiceContext, CardModel card, bool fromHandDraw)
        {
            if (card == this)
                await CardCmd.AutoPlay(choiceContext, this, null);
        }

        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            Creature hit = CombatState!.HittableEnemies[0];
            object?[] given = [choiceContext, hit, 4m, ValueProp.Move, Owner.Creature];
            await (Task)damage
                .Single(m => m.GetParameters() is [_, var on, var amount, _, _]
                    && on.ParameterType == typeof(Creature)
                    && amount.ParameterType == typeof(decimal)
                    && m.GetParameters()[4].ParameterType == typeof(Creature)
                )
                .Invoke(null, given)!;
        }
    }

    private sealed class BruisedPower : Bruise;

    /// <summary>
    ///     Gives its owner Strength as their turn ends.
    /// </summary>
    internal sealed class ZealPower : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == Owner.Side)
                await PowerCmd.Apply<StrengthPower>(choiceContext, Owner, Amount, Owner, null);
        }
    }

    /// <summary>
    ///     Hits its owner with an attack as their turn ends.
    /// </summary>
    internal sealed class RecoilPower : PowerModel
    {
        public override PowerType Type => PowerType.Debuff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public CardModel? Card { get; set; }

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == Owner.Side)
                await CreatureCmd.Damage(choiceContext, Owner, Amount, ValueProp.Move, Card, null);
        }
    }

    /// <summary>
    ///     Gives whoever applied it block when its owner dies, in a variable made for the command.
    /// </summary>
    private sealed class KeepsakePower : PowerModel
    {
        public override PowerType Type => PowerType.Debuff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override async Task AfterDeath(
            PlayerChoiceContext choiceContext,
            Creature creature,
            CardModel? source,
            bool wasRemovalPrevented,
            float deathAnimLength
        )
        {
            if (creature == Owner && Applier is not null)
                await CreatureCmd.GainBlock(Applier, new BlockVar(Amount, ValueProp.Unpowered), null);
        }
    }

    /// <summary>
    ///     Has its owner hurt whoever applied it on the owner's death.
    /// </summary>
    private sealed class RancourPower : PowerModel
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
            if (creature == Owner && Applier is not null)
                await CreatureCmd.Damage(choiceContext, Applier, new DamageVar(Amount, ValueProp.Unpowered), Owner);
        }
    }

    /// <summary>
    ///     Brings its owner back from death, who then hurts whoever applied it.
    /// </summary>
    private sealed class RevenantPower : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override bool ShouldDie(Creature creature)
        {
            return creature != Owner;
        }

        public override async Task AfterPreventingDeath(Creature creature)
        {
            await CreatureCmd.Heal(Owner, 5m);
            if (Applier is not null)
                await CreatureCmd.Damage(
                    new BlockingPlayerChoiceContext(),
                    Applier,
                    new DamageVar(Amount, ValueProp.Unpowered),
                    Owner
                );
        }
    }

    /// <summary>
    ///     Gives its owner Block the first time that something hurts them.
    /// </summary>
    private sealed class StirredPower : PowerModel
    {
        private int hurt;

        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override async Task AfterDamageReceived(
            PlayerChoiceContext choiceContext,
            Creature target,
            DamageResult result,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource
        )
        {
            if (target != Owner || hurt > 0)
                return;

            hurt = 1;
            await CreatureCmd.GainBlock(Owner, Amount, ValueProp.Unpowered, null);
        }
    }

    private sealed class SappedPower : PowerModel
    {
        private int? most;
        private bool waits;

        public override PowerType Type => PowerType.Debuff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override Task AfterApplied(Creature? applier, CardModel? cardSource)
        {
            waits = true;
            return Task.CompletedTask;
        }

        public override async Task AfterSideTurnStart(
            CombatSide side,
            IReadOnlyList<Creature> participants,
            ICombatState combatState
        )
        {
            if (!Owner.IsAlive || !participants.Contains(Owner))
                return;

            Flash();
            IEnumerable<DamageResult> results = await CreatureCmd.Damage(
                new ThrowingPlayerChoiceContext(),
                Owner,
                Amount,
                ValueProp.Unblockable | ValueProp.Unpowered,
                null,
                null
            );
            most = Owner.Side == CombatSide.Enemy
                ? results.Where(r => r.Receiver == Owner).Sum(r => r.UnblockedDamage)
                : null;
            waits = false;
            Bars.Refresh(Owner);
        }

        public override async Task BeforeSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (!Owner.IsAlive
                || waits
                || side != Owner.Side
                || !participants.Contains(Owner)
                || (Owner.Side == CombatSide.Enemy && Owner.GetPowerAmount<DoomPower>() >= Owner.CurrentHp))
                return;

            int healed = most is
                { } cap
                ? Math.Min(Amount, cap)
                : Amount;
            most = null;
            Task heal;
            using (new Cap(Owner, healed))
                heal = CreatureCmd.Heal(Owner, healed);

            waits = true;
            Bars.Refresh(Owner);
            await heal;
        }

        private sealed class Cap : IDisposable
        {
            [ThreadStatic]
            private static Creature? on;

            [ThreadStatic]
            private static decimal most;

            private readonly Creature? before = on;
            private readonly decimal mostBefore = most;

            public Cap(Creature target, decimal cap)
            {
                on = target;
                most = Math.Max(0m, cap);
            }

            public void Dispose()
            {
                on = before;
                most = mostBefore;
            }
        }
    }

    /// <summary>
    ///     Draws the bars again that the mod has changed.
    /// </summary>
    private static class Bars
    {
        private static readonly ConditionalWeakTable<NHealthBar, object> all = new();

        public static void Refresh(Creature creature)
        {
            foreach (KeyValuePair<NHealthBar, object> bar in all)
            {
                if (GodotObject.IsInstanceValid(bar.Key)
                    && Traverse.Create(bar.Key).Field("_creature").GetValue<Creature>() == creature)
                    bar.Key.RefreshValues();
            }
        }
    }

    private sealed class CountedPower : Bruise
    {
        private static int Copies { get; set; }

        protected override void AfterCloned()
        {
            base.AfterCloned();
            Copies++;
        }
    }

    private abstract class Blow<T>() : CardModel(1, CardType.Attack, CardRarity.Common, TargetType.AnyEnemy)
        where T : PowerModel
    {
        protected override async Task OnPlay(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            await PowerCmd.Apply<T>(choiceContext, cardPlay.Target!, 2m, Owner.Creature, this);
            await DamageCmd.Attack(6m).FromCard(this, cardPlay).Targeting(cardPlay.Target!).Execute(choiceContext);
        }
    }

    private sealed class BruisingBlow : Blow<BruisedPower>;

    private sealed class CountingBlow : Blow<CountedPower>;
}
