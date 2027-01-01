using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Godot;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds under another mod's rule of the run, which can hold any number of charms. A charm
///     belongs to no creature, and most of them do nothing in most hooks.
/// </summary>
public sealed class RuleTests : IDisposable
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(CharmRule), typeof(TollRule), typeof(DebtRule), typeof(PanelRule), typeof(DawnRule), typeof(GraspRule),
        typeof(DetourRule), typeof(ReturnRule), typeof(FuryRule), typeof(SlotRule), typeof(EchoPower),
        typeof(LungePower),
    ];

    public void Dispose()
    {
        CharmRule.Charms = [];
    }

    [GameTheory]
    [InlineData(null, false)]
    [InlineData(typeof(StrikeIronclad), false)]
    [InlineData(typeof(Bash), false)]
    [InlineData(null, true)]
    [InlineData(typeof(StrikeIronclad), true)]
    [InlineData(typeof(DefendIronclad), true)]
    public void ARuleWithNothingToDoInTheRoundLeavesNoMark(Type? type, bool hasCharm)
    {
        CharmRule.Charms = hasCharm ? [new Spite()] : [];

        Comparison comparison = Play(type);

        Assert.Null(comparison.Refused);
        Assert.Empty(comparison.Differences);
        Assert.Empty(comparison.Unread);
    }

    [GameFact]
    public void ARuleThatActsInTheRoundMarksEveryNumber()
    {
        CharmRule.Charms = [new Mending()];

        Assert.Equal(["MODIFIER.CHARM_RULE"], Play(null).Unread);
    }

    /// <summary>
    ///     The rule only answers a card that leaves a pile of the mod's own, and nothing here takes one from
    ///     there.
    /// </summary>
    [GameTheory]
    [InlineData(null)]
    [InlineData(typeof(StrikeIronclad))]
    [InlineData(typeof(ShrugItOff))]
    public void ARuleThatWatchesAModsPileLeavesNoMark(Type? type)
    {
        using Fight fight = new(2, rule: typeof(SlotRule));
        fight.Add(PileType.Draw, typeof(DefendIronclad));
        CardModel? card = type is null ? null : fight.Add(PileType.Hand, type);

        Comparison comparison = fight.Play(card, card is null ? null : fight.TargetFor(card));

        comparison.Refused.ShouldBeNull();
        comparison.Unread.ShouldBeEmpty();
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     The card would move itself once it is drawn, and nothing draws before the forecast ends.
    /// </summary>
    [GameFact]
    public void ACardThatWaitsToBeDrawnTakesNothingFromAModsPile()
    {
        using Fight fight = new(2, rule: typeof(SlotRule));
        fight.Add(PileType.Draw, typeof(ModdedPowerTests.Flicker));

        Comparison comparison = fight.Play();

        comparison.Unread.ShouldBeEmpty();
        comparison.Differences.ShouldBeEmpty();
    }

    [GameFact]
    public void ARuleThatStartsToActIsSeenAtOnce()
    {
        using Fight fight = new(2, rule: typeof(CharmRule));
        CreatureId enemy = CreatureMap.IdOf(fight.Enemies[0]);
        fight.Forecast()!.For(enemy).NotPreviewed.ShouldBeEmpty();

        CharmRule.Charms = [new Mending()];
        fight.Forecast()!.For(enemy).NotPreviewed.ShouldBe(["MODIFIER.CHARM_RULE"]);

        CharmRule.Charms = [];
        fight.Forecast()!.For(enemy).NotPreviewed.ShouldBeEmpty();
    }

    /// <summary>
    ///     Slippery only makes the enemy itself lose less HP. Strength makes it hit you harder, and Suck gives
    ///     it Strength. Bristle answers your hit, and Leer looks for an enemy before it does anything to you.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Mending), false)]
    [InlineData(typeof(Varnish), false)]
    [InlineData(typeof(Rage), true)]
    [InlineData(typeof(Hunger), true)]
    [InlineData(typeof(Bristle), true)]
    [InlineData(typeof(Leer), true)]
    public void ARuleOnlyMarksWhomItCanChange(Type charm, bool reachesYou)
    {
        CharmRule.Charms = [(Charm)Activator.CreateInstance(charm)!];
        using Fight fight = new(2, rule: typeof(CharmRule));
        ForecastResult forecast = fight.Forecast()!;

        forecast.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed.ShouldBe(["MODIFIER.CHARM_RULE"]);
        forecast.For(CreatureMap.IdOf(fight.You)).NotPreviewed.Any().ShouldBe(reachesYou);
        fight.Play().Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     Strength and Draw Cards Next Turn change nothing before the next turn. The others leave another
    ///     number for HP or block by then.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Dusk<StrengthPower>), false)]
    [InlineData(typeof(Dusk<DrawCardsNextTurnPower>), false)]
    [InlineData(typeof(Dusk<PlatingPower>), true)]
    [InlineData(typeof(Dusk<DexterityPower>), true)]
    [InlineData(typeof(Dusk<VulnerablePower>), true)]
    [InlineData(typeof(Dusk<PoisonPower>), true)]
    [InlineData(typeof(Dusk<BarricadePower>), true)]
    [InlineData(typeof(Dusk<FlexPotionPower>), true)]
    public void APowerThatWaitsForTheNextTurnLeavesNoMark(Type charm, bool isInDoubt)
    {
        foreach (CombatSide side in (CombatSide[])[CombatSide.Player, CombatSide.Enemy])
        {
            CharmRule.Charms = [(Charm)Activator.CreateInstance(charm, side, side)!];

            Comparison comparison = Play(null);

            comparison.Differences.ShouldBeEmpty();
            comparison.Unread.ShouldBe(isInDoubt ? ["MODIFIER.CHARM_RULE"] : [], $"{side}");
        }
    }

    /// <summary>
    ///     The enemies have yet to attack when your turn ends. Nothing says who gains it when the charm
    ///     gives it to everyone, so that always leaves a mark.
    /// </summary>
    [GameTheory]
    [InlineData(CombatSide.Player, CombatSide.Enemy, true)]
    [InlineData(CombatSide.Player, CombatSide.None, true)]
    [InlineData(CombatSide.Enemy, CombatSide.Player, false)]
    [InlineData(CombatSide.Enemy, CombatSide.None, true)]
    public void StrengthMattersToWhoHasYetToAttack(CombatSide turn, CombatSide gaining, bool isInDoubt)
    {
        CharmRule.Charms = [new Dusk<StrengthPower>(turn, gaining)];

        Comparison comparison = Play(null);

        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldBe(isInDoubt ? ["MODIFIER.CHARM_RULE"] : []);
    }

    [GameFact]
    public void ACharmBehindOneThatWaitsStillMarks()
    {
        CharmRule.Charms = [new Dusk<StrengthPower>(CombatSide.Enemy, CombatSide.Enemy), new Mending()];

        Play(null).Unread.ShouldBe(["MODIFIER.CHARM_RULE"]);
    }

    /// <summary>
    ///     Echo answers the Strength with damage to you, and Lunge attacks with it.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(EchoPower))]
    [InlineData(typeof(LungePower))]
    public void StrengthThatAnotherPowerUsesMarks(Type power)
    {
        CharmRule.Charms = [new Dusk<StrengthPower>(CombatSide.Enemy, CombatSide.Enemy)];
        using Fight fight = new(2, rule: typeof(CharmRule));
        fight.Give(fight.Enemies[0], power, 2);

        fight.Play().Unread.ShouldContain("MODIFIER.CHARM_RULE");
    }

    /// <summary>
    ///     You attack once more after your turn ends.
    /// </summary>
    [GameFact]
    public void StrengthBeforeAnExtraTurnMarks()
    {
        CharmRule.Charms = [new Dusk<StrengthPower>(CombatSide.Player, CombatSide.Player)];
        using Fight fight = new(2, rule: typeof(CharmRule));
        fight.Give<ExtraTurnPower>(fight.You, 1);

        fight.Play().Unread.ShouldContain("MODIFIER.CHARM_RULE");
    }

    /// <summary>
    ///     The poison would kill the first enemy before it hits you, and the rule heals it first.
    /// </summary>
    [GameTheory]
    [InlineData(3, true)]
    [InlineData(1, false)]
    public void ARuleThatKeepsAnEnemyAliveMarksWhoItHits(int poison, bool isInDoubt)
    {
        CharmRule.Charms = [new Mending()];
        using Fight fight = new(2, rule: typeof(CharmRule));
        Fight.SetHp(fight.Enemies[0], 3, 40);
        fight.Give<PoisonPower>(fight.Enemies[0], poison);

        fight.Forecast()!.For(CreatureMap.IdOf(fight.You)).NotPreviewed.Any().ShouldBe(isInDoubt);
        fight.EndTurn();
        fight.You.CurrentHp.ShouldBe(60);
    }

    /// <summary>
    ///     The enemies have hit nobody yet, so the block they get for it isn't due until they do.
    /// </summary>
    [GameFact]
    public void ARuleThatActsOnWhatItWritesDownInTheRoundMarksEveryNumber()
    {
        CharmRule.Charms = [new Momentum()];

        Assert.Equal(["MODIFIER.CHARM_RULE"], Play(null).Unread);
    }

    /// <summary>
    ///     The enemy hits harder for each debuff it has, and the card gives it one.
    /// </summary>
    [GameFact]
    public void ACardThatChangesWhatARuleCountsHasNoPreview()
    {
        CharmRule.Charms = [new Spite()];

        Assert.NotNull(Play(typeof(Bash)).Refused);
    }

    /// <summary>
    ///     The rule takes its 2 with nobody behind it, once the card is done. So your Strength adds
    ///     nothing to it, the block that the card gives stops it, and only the card's own hits meet Thorns.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad), 77)]
    [InlineData(typeof(DefendIronclad), 80)]
    [InlineData(typeof(Bloodletting), 75)]
    public void WhatARuleTakesForACardIsPartOfThePreview(Type type, int hp)
    {
        using Fight fight = new(damage: 0, rule: typeof(TollRule));
        fight.Give<StrengthPower>(fight.You, 3).Give<ThornsPower>(fight.Enemies[0], 1);
        CardModel card = fight.Add(PileType.Hand, type);

        Comparison comparison = fight.Play(card, fight.TargetFor(card));

        comparison.Refused.ShouldBeNull();
        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldBeEmpty();
        fight.You.CurrentHp.ShouldBe(hp);
    }

    /// <summary>
    ///     Inferno burns every enemy for 4 when you lose HP on your turn, whoever takes it.
    /// </summary>
    [GameFact]
    public void WhatAnswersARuleDuringACardIsPartOfThePreview()
    {
        using Fight fight = new(2, 0, rule: typeof(TollRule));
        fight.Give<InfernoPower>(fight.You, 4);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, typeof(Inflame)));

        comparison.Refused.ShouldBeNull();
        comparison.Differences.ShouldBeEmpty();
        fight.Enemies.ShouldAllBe(e => e.CurrentHp == 36);
    }

    /// <summary>
    ///     The rule has nothing to do in the round until you play a card.
    /// </summary>
    [GameFact]
    public void ACardThatARuleActsOnLaterMarksEveryNumber()
    {
        using Fight fight = new(rule: typeof(DebtRule));

        fight.Play().Unread.ShouldBeEmpty();
        fight.Play(fight.Add(PileType.Hand, typeof(DefendIronclad))).Unread.ShouldBe(["MODIFIER.DEBT_RULE"]);
    }

    /// <summary>
    ///     The rule tells every charm of a death, and most of them do nothing about it.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Spite), false)]
    [InlineData(typeof(Grudge), true)]
    public void ACardThatKillsHasAPreviewUnlessARuleActsOnTheDeath(Type charm, bool isRefused)
    {
        CharmRule.Charms = [(Charm)Activator.CreateInstance(charm)!];
        using Fight fight = new(2, rule: typeof(CharmRule));
        Fight.SetHp(fight.Enemies[0], 3, 40);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);

        (comparison.Refused is not null).ShouldBe(isRefused);
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     Ascender's Bane exhausts at the end of the turn if the card leaves it in your hand.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Spite), (int)PileType.Draw, false)]
    [InlineData(typeof(Spite), (int)PileType.Hand, false)]
    [InlineData(typeof(Cinder), (int)PileType.Draw, true)]
    public void ACardThatDrawsHasAPreviewUnlessARuleActsOnAnExhaust(Type charm, int pile, bool isRefused)
    {
        CharmRule.Charms = [(Charm)Activator.CreateInstance(charm)!];
        using Fight fight = new(rule: typeof(CharmRule));
        fight.Add((PileType)pile, typeof(AscendersBane));

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, typeof(ShrugItOff)), null);

        (comparison.Refused is not null).ShouldBe(isRefused);
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     An orb hits an enemy, and the rule listens to hits. It never changes which charms it has, and
    ///     Diary only keeps whom the last hit was on, but Reprisal goes by the hits it has noted.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Zap), typeof(Spite), false)]
    [InlineData(typeof(Dualcast), typeof(Spite), false)]
    [InlineData(typeof(Dualcast), typeof(Diary), false)]
    [InlineData(typeof(Dualcast), typeof(Reprisal), true)]
    public void AnOrbOnlyCastsDoubtOnWhatARuleNotes(Type card, Type charm, bool isRefused)
    {
        CharmRule.Charms = [(Charm)Activator.CreateInstance(charm)!];
        using Fight fight = new(rule: typeof(CharmRule));
        fight.AddOrb(typeof(LightningOrb), 3);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, card), null);

        (comparison.Refused is not null).ShouldBe(isRefused);
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     The rule takes apart where each card goes and puts it together again, and sends only your Bash
    ///     elsewhere. Feel No Pain answers a card that exhausts.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad), false)]
    [InlineData(typeof(Bash), true)]
    public void OnlyACardThatARuleSendsElsewhereHasNoPreview(Type type, bool isRefused)
    {
        using Fight fight = new(rule: typeof(DetourRule));
        fight.Give<FeelNoPainPower>(fight.You, 3);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, type), fight.Enemies[0]);

        (comparison.Refused is not null).ShouldBe(isRefused);
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     The code that draws the panel has no end that anyone can see, and it goes through the same list
    ///     as the rest of the rule.
    /// </summary>
    [GameTheory]
    [InlineData("thorns", false)]
    [InlineData("mending", true)]
    public void ARuleThatDrawsWhatItHoldsOnlyLeavesAMarkWhenThatActs(string held, bool isMarked)
    {
        PanelRule.Offered = [held];
        using Fight fight = new(2, rule: typeof(PanelRule));
        foreach (PanelRule rule in fight.You.Player!.RunState.Modifiers.OfType<PanelRule>())
            rule.Held();

        Comparison comparison = fight.Play();

        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldBe(isMarked ? ["MODIFIER.PANEL_RULE"] : []);
    }

    /// <summary>
    ///     The rule heals the enemies as the second round starts, right after the first forecast's
    ///     end.
    /// </summary>
    [GameFact]
    public void ARuleThatActsAsTheNextRoundStartsLeavesNoMark()
    {
        using Fight fight = new(2, rule: typeof(DawnRule));

        fight.AssertRight();
        fight.AssertRight();
    }

    /// <summary>
    ///     Your next hand comes after the forecast's end.
    /// </summary>
    [GameFact]
    public void ARuleThatLooksAtTheNextHandLeavesNoMark()
    {
        using Fight fight = new(rule: typeof(GraspRule));
        fight.Add(PileType.Draw, typeof(StrikeIronclad));

        fight.AssertRight();
    }

    /// <summary>
    ///     Nobody deals the damage of Demise and Insatiable Dominion, and the owner deals the others.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(DemisePower), true)]
    [InlineData(typeof(ConstrictPower), true)]
    [InlineData(typeof(DisintegrationPower), true)]
    [InlineData(typeof(PoisonPower), true)]
    [InlineData(typeof(DemisePower), false)]
    [InlineData(typeof(InsatiableDominionPower), false)]
    public void ARuleThatRaisesWhatCreaturesDealOnlyRaisesDealtDamage(Type power, bool isOnEnemy)
    {
        using Fight fight = new(rule: typeof(FuryRule));
        fight.Give(isOnEnemy ? fight.Enemies[0] : fight.You, power, 8);

        fight.Play().Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     The game tells the rule of an Osty that comes back, and that is never an enemy.
    /// </summary>
    [GameTheory]
    [InlineData(false, (int)CombatSide.Player, false)]
    [InlineData(true, (int)CombatSide.Player, true)]
    [InlineData(true, (int)CombatSide.Enemy, false)]
    public void ARuleThatWaitsForOstyOnlyLeavesAMarkWhenOneCanComeBack(bool hasOsty, int side, bool isMarked)
    {
        ReturnRule.Side = (CombatSide)side;
        using Fight fight = new(rule: typeof(ReturnRule));
        if (hasOsty)
            fight.SummonOsty(6);

        Comparison comparison = fight.Play();

        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldBe(isMarked ? ["MODIFIER.RETURN_RULE"] : []);
    }

    private static Comparison Play(Type? type)
    {
        using Fight fight = new(2, rule: typeof(CharmRule));
        CardModel? card = type is null ? null : fight.Add(PileType.Hand, type);
        return fight.Play(card, card is null ? null : fight.TargetFor(card));
    }

    private abstract class Charm
    {
        public virtual Task OnTurnStart(CharmRule rule, ICombatState combat, CombatSide side)
        {
            return Task.CompletedTask;
        }

        public virtual Task OnTurnEnd(CharmRule rule, CombatSide side, IEnumerable<Creature> participants)
        {
            return Task.CompletedTask;
        }

        public virtual void OnHit(CharmRule rule, Creature dealer) { }

        public virtual void OnLoss(Creature creature) { }

        public virtual Task OnBlow(Creature target, Creature? dealer)
        {
            return Task.CompletedTask;
        }

        public virtual Task OnDeath(Creature dying)
        {
            return Task.CompletedTask;
        }

        public virtual Task OnExhaust(CardModel card)
        {
            return Task.CompletedTask;
        }

        public virtual Task OnPlay(CharmRule rule, CardPlay play)
        {
            return Task.CompletedTask;
        }

        public virtual decimal Strengthen(Creature dealer)
        {
            return 1m;
        }
    }

    private sealed class Cinder : Charm
    {
        public override async Task OnExhaust(CardModel card)
        {
            await CreatureCmd.GainBlock(card.Owner.Creature, 3m, ValueProp.Unpowered, null);
        }
    }

    private sealed class Mending : Charm
    {
        public override async Task OnTurnStart(CharmRule rule, ICombatState combat, CombatSide side)
        {
            if (side != CombatSide.Enemy)
                return;

            foreach (Creature enemy in combat.Enemies.ToList())
                await CreatureCmd.Heal(enemy, 2m);
        }
    }

    private sealed class Varnish : Charm
    {
        public override async Task OnTurnStart(CharmRule rule, ICombatState combat, CombatSide side)
        {
            foreach (Creature enemy in combat.GetOpponentsOf(combat.Allies[0]).Where(e => e.IsAlive))
                await PowerCmd.Apply<SlipperyPower>(new BlockingPlayerChoiceContext(), enemy, 1m, null, null);
        }
    }

    private sealed class Hunger : Charm
    {
        public override async Task OnTurnStart(CharmRule rule, ICombatState combat, CombatSide side)
        {
            foreach (Creature enemy in combat.Enemies.ToList())
                await PowerCmd.Apply<SuckPower>(new BlockingPlayerChoiceContext(), enemy, 1m, null, null);
        }
    }

    private sealed class Rage : Charm
    {
        public override async Task OnTurnStart(CharmRule rule, ICombatState combat, CombatSide side)
        {
            foreach (Creature enemy in combat.Enemies.ToList())
                await PowerCmd.Apply<StrengthPower>(new BlockingPlayerChoiceContext(), enemy, 1m, null, null);
        }
    }

    private sealed class Bristle : Charm
    {
        public override async Task OnBlow(Creature target, Creature? dealer)
        {
            if (target.IsEnemy && dealer is { IsPlayer: true })
                await CreatureCmd.Damage(new BlockingPlayerChoiceContext(), dealer, 1m, ValueProp.Unblockable, null, null, null);
        }
    }

    private sealed class Leer : Charm
    {
        public override async Task OnTurnStart(CharmRule rule, ICombatState combat, CombatSide side)
        {
            if (side == CombatSide.Enemy && combat.Enemies.Any(e => e.IsAlive))
                await PowerCmd.Apply<FrailPower>(new BlockingPlayerChoiceContext(), combat.Allies, 1m, null, null);
        }
    }

    /// <summary>
    ///     Gives a power as the turn of <paramref name="turn"/> ends, to everyone unless
    ///     <paramref name="gaining"/> is a side.
    /// </summary>
    private sealed class Dusk<T>(CombatSide turn, CombatSide gaining) : Charm where T : PowerModel
    {
        public override async Task OnTurnEnd(CharmRule rule, CombatSide side, IEnumerable<Creature> participants)
        {
            if (side != turn)
                return;

            ICombatState combat = participants.First().CombatState!;
            IEnumerable<Creature> given = gaining switch
            {
                CombatSide.Enemy => combat.Enemies,
                CombatSide.Player => combat.PlayerCreatures,
                _ => combat.Creatures,
            };
            foreach (Creature creature in given.ToList())
                await PowerCmd.Apply<T>(new BlockingPlayerChoiceContext(), creature, 1m, null, null);
        }
    }

    private sealed class Momentum : Charm
    {
        public override async Task OnTurnEnd(CharmRule rule, CombatSide side, IEnumerable<Creature> participants)
        {
            if (side != CombatSide.Enemy)
                return;

            foreach (Creature enemy in rule.Landed.ToList())
                await CreatureCmd.GainBlock(enemy, 3m, ValueProp.Unpowered, null);
        }

        public override void OnHit(CharmRule rule, Creature dealer)
        {
            rule.Landed.Add(dealer);
        }
    }

    private sealed class Diary : Charm
    {
        private Creature? last;

        public override void OnLoss(Creature creature)
        {
            if (creature != last)
                last = creature;
        }
    }

    private sealed class Reprisal : Charm
    {
        public override void OnHit(CharmRule rule, Creature dealer)
        {
            rule.Landed.Add(dealer);
        }

        public override async Task OnPlay(CharmRule rule, CardPlay play)
        {
            foreach (Creature enemy in rule.Landed.ToList())
                await CreatureCmd.GainBlock(enemy, 3m, ValueProp.Unpowered, null);
        }
    }

    private sealed class Grudge : Charm
    {
        public override async Task OnDeath(Creature dying)
        {
            foreach (Creature enemy in dying.CombatState!.Enemies.Where(e => e != dying).ToList())
                await CreatureCmd.GainBlock(enemy, 3m, ValueProp.Unpowered, null);
        }
    }

    private sealed class Spite : Charm
    {
        public override decimal Strengthen(Creature dealer)
        {
            return 1m + dealer.Powers.Count(p => p.Type == PowerType.Debuff);
        }
    }

    /// <summary>
    ///     Goes through the charms in every hook, as a mod that offers many does.
    /// </summary>
    private sealed class CharmRule : ModifierModel
    {
        public readonly HashSet<Creature> Landed = [];
        public static Charm[] Charms { get; set; } = [];

        public override async Task BeforeSideTurnStart(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IReadOnlyList<Creature> participants,
            ICombatState combatState
        )
        {
            Walk walk = new(Charms);
            while (walk.Next(out Charm? charm))
                await charm!.OnTurnStart(this, combatState, side);

            Landed.Clear();
        }

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            Walk walk = new(Charms);
            while (walk.Next(out Charm? charm))
                await charm!.OnTurnEnd(this, side, participants);
        }

        public override Task AfterDamageGiven(
            PlayerChoiceContext choiceContext,
            Creature? dealer,
            DamageResult result,
            ValueProp props,
            Creature target,
            CardModel? cardSource
        )
        {
            Walk walk = new(Charms);
            while (dealer is
                   {
                       IsEnemy: true,
                   }
                   && walk.Next(out Charm? charm))
                charm!.OnHit(this, dealer);

            return Task.CompletedTask;
        }

        public override async Task AfterDamageReceived(
            PlayerChoiceContext choiceContext,
            Creature target,
            DamageResult result,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource
        )
        {
            Walk walk = new(Charms);
            while (walk.Next(out Charm? charm))
                await charm!.OnBlow(target, dealer);
        }

        public override Task AfterCurrentHpChanged(Creature creature, decimal delta)
        {
            Walk walk = new(Charms);
            while (walk.Next(out Charm? charm))
                charm!.OnLoss(creature);

            return Task.CompletedTask;
        }

        public override async Task BeforeDeath(Creature creature)
        {
            Walk walk = new(Charms);
            while (walk.Next(out Charm? charm))
                await charm!.OnDeath(creature);
        }

        public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            Walk walk = new(Charms);
            while (walk.Next(out Charm? charm))
                await charm!.OnPlay(this, cardPlay);
        }

        public override async Task AfterCardExhausted(
            PlayerChoiceContext choiceContext,
            CardModel card,
            bool causedByEthereal
        )
        {
            Walk walk = new(Charms);
            while (walk.Next(out Charm? charm))
                await charm!.OnExhaust(card);
        }

        public override decimal ModifyDamageMultiplicative(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay
        )
        {
            decimal strength = 1m;
            Walk walk = new(Charms);
            while (dealer is
                   {
                       IsEnemy: true,
                   }
                   && walk.Next(out Charm? charm))
                strength *= charm!.Strengthen(dealer);

            return strength;
        }
    }

    /// <summary>
    ///     Takes 2 HP from a player for each card they live through, and nobody deals it.
    /// </summary>
    private sealed class TollRule : ModifierModel
    {
        public override async Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            Creature player = cardPlay.Card.Owner.Creature;
            if (!player.IsDead)
                await CreatureCmd.Damage(choiceContext, player, 2m, ValueProp.Unpowered, null, null, null);
        }
    }

    /// <summary>
    ///     Takes 1 HP from a player at the end of the turn for each card they played in it.
    /// </summary>
    private sealed class DebtRule : ModifierModel
    {
        private int owed;

        public override Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
        {
            owed++;
            return Task.CompletedTask;
        }

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side != CombatSide.Player || owed == 0)
                return;

            foreach (Creature player in participants.ToList())
                await CreatureCmd.Damage(choiceContext, player, owed, ValueProp.Unblockable, null, null, null);

            owed = 0;
        }
    }

    /// <summary>
    ///     Hurts the players when its owner gains Strength.
    /// </summary>
    private sealed class EchoPower : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override async Task AfterPowerAmountChanged(
            PlayerChoiceContext choiceContext,
            PowerModel power,
            decimal amount,
            Creature? applier,
            CardModel? cardSource
        )
        {
            if (power is StrengthPower && power.Owner == Owner)
                await CreatureCmd.Damage(choiceContext, CombatState.PlayerCreatures, Amount, ValueProp.Unpowered, Owner);
        }
    }

    /// <summary>
    ///     Attacks the players after its owner's turn has ended.
    /// </summary>
    private sealed class LungePower : PowerModel
    {
        public override PowerType Type => PowerType.Buff;
        public override PowerStackType StackType => PowerStackType.Counter;

        public override async Task AfterSideTurnEndLate(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == Owner.Side)
                await CreatureCmd.Damage(choiceContext, CombatState.PlayerCreatures, Amount, ValueProp.Move, Owner);
        }
    }

    /// <summary>
    ///     Heals the owner of a card that leaves the mod's own pile.
    /// </summary>
    private sealed class SlotRule : ModifierModel
    {
        private static PileType Slot { get; set; } = (PileType)4_711;

        public override async Task AfterCardChangedPilesLate(
            CardModel card,
            PileType oldPileType,
            AbstractModel? clonedBy
        )
        {
            if (oldPileType == Slot && card.Pile?.Type != Slot)
                await CreatureCmd.Heal(card.Owner.Creature, 1m);
        }
    }

    private sealed class DetourRule : ModifierModel
    {
        public override CardLocation ModifyCardPlayResultLocation(
            CardModel card,
            bool isAutoPlay,
            ResourceInfo resources,
            CardLocation location
        )
        {
            (PileType pile, CardPilePosition position) = Detour(card, location.pileType, location.position);
            location.pileType = pile;
            location.position = position;
            return location;
        }

        private static (PileType Pile, CardPilePosition Position) Detour(
            CardModel card,
            PileType pile,
            CardPilePosition position
        )
        {
            return card is Bash ? (PileType.Exhaust, position) : (pile, position);
        }
    }

    /// <summary>
    ///     Works out what it holds once, and draws that in a panel whenever something may have changed.
    /// </summary>
    private sealed class PanelRule : ModifierModel
    {
        private List<string>? held;
        public static List<string>? Offered { get; set; }

        public List<string> Held()
        {
            return held ??= Offered!.Where(o => o.Length > 0).OrderByDescending(o => o).ToList();
        }

        public override Task AfterOstyRevived(Creature osty)
        {
            Panel.Refresh(this);
            return Task.CompletedTask;
        }

        public override async Task BeforeSideTurnStart(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IReadOnlyList<Creature> participants,
            ICombatState combatState
        )
        {
            Panel.Refresh(this);
            if (side != CombatSide.Enemy || !Held().Contains("mending"))
                return;

            foreach (Creature enemy in combatState.Enemies.ToList())
                await CreatureCmd.Heal(enemy, 2m);
        }
    }

    /// <summary>
    ///     A panel on the screen, which nothing in the fight looks at.
    /// </summary>
    private static class Panel
    {
        private static Label? badge;
        private static HBoxContainer? strip;

        public static void Refresh(PanelRule rule)
        {
            if (NGame.IsMainThread())
                Draw(rule);
            else
                Callable.From(() => Draw(rule)).CallDeferred();
        }

        private static void Draw(PanelRule rule)
        {
            List<string> held = rule.Held();
            if (NRun.Instance?.GlobalUi is not
                { } screen)
                return;

            strip ??= new HBoxContainer();
            Fill(strip, held);
            badge = FindLabel(screen);
        }

        private static void Fill(HBoxContainer row, IReadOnlyList<string> held)
        {
            foreach (Node old in row.GetChildren())
                old.QueueFree();

            for (int i = 0; i < row.GetChildCount(); i++)
            {
                foreach (string name in held)
                    row.AddChild(new Label { Text = badge is null ? name : $"{name} {i}" });
            }
        }

        private static Label? FindLabel(Node node)
        {
            foreach (Node child in node.GetChildren())
            {
                if (child is Label label || (label = FindLabel(child)!) is not null)
                    return label;
            }

            return null;
        }
    }

    /// <summary>
    ///     Heals every enemy by 2 as the second round starts.
    /// </summary>
    private sealed class DawnRule : ModifierModel
    {
        public override async Task BeforeSideTurnStart(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IReadOnlyList<Creature> participants,
            ICombatState combatState
        )
        {
            if (side != CombatSide.Player || combatState.RoundNumber != 2)
                return;

            foreach (Creature enemy in combatState.Enemies.ToList())
                await CreatureCmd.Heal(enemy, 2m);
        }
    }

    /// <summary>
    ///     Takes 1 HP from each player who starts a turn with a card in hand.
    /// </summary>
    private sealed class GraspRule : ModifierModel
    {
        public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
        {
            if (PileType.Hand.GetPile(player).Cards.Count > 0)
                await CreatureCmd.Damage(choiceContext, player.Creature, 1m, ValueProp.Unblockable, null, null, null);
        }
    }

    /// <summary>
    ///     Doubles all damage that a creature deals.
    /// </summary>
    private sealed class FuryRule : ModifierModel
    {
        public override decimal ModifyDamageMultiplicative(
            Creature? target,
            decimal amount,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource,
            CardPlay? cardPlay
        )
        {
            return dealer is null ? 1m : 2m;
        }
    }

    /// <summary>
    ///     Heals every enemy by 2 when a creature on <see cref="Side"/> comes back.
    /// </summary>
    private sealed class ReturnRule : ModifierModel
    {
        public static CombatSide Side { get; set; }

        public override async Task AfterOstyRevived(Creature osty)
        {
            if (osty.Side != Side)
                return;

            foreach (Creature enemy in osty.CombatState!.Enemies.ToList())
                await CreatureCmd.Heal(enemy, 2m);
        }
    }

    private struct Walk(Charm[] charms)
    {
        private readonly Charm[] charms = charms;
        private int at = -1;

        public bool Next(out Charm? charm)
        {
            at++;
            charm = at < charms.Length ? charms[at] : null;
            return charm is not null;
        }
    }
}
