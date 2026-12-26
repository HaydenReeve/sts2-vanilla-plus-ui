using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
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
    public static IReadOnlyList<Type> Added { get; } = [typeof(CharmRule)];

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

    [GameFact]
    public void ARuleThatStartsToActIsSeenAtOnce()
    {
        using Fight fight = new(2, rule: typeof(CharmRule));
        CreatureId you = CreatureMap.IdOf(fight.You);
        fight.Forecast()!.For(you).NotPreviewed.ShouldBeEmpty();

        CharmRule.Charms = [new Mending()];
        fight.Forecast()!.For(you).NotPreviewed.ShouldBe(["MODIFIER.CHARM_RULE"]);

        CharmRule.Charms = [];
        fight.Forecast()!.For(you).NotPreviewed.ShouldBeEmpty();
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

        public virtual void OnHit(CharmRule rule, Creature dealer) { }

        public virtual decimal Strengthen(Creature dealer)
        {
            return 1m;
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

    private sealed class Momentum : Charm
    {
        public override async Task OnTurnStart(CharmRule rule, ICombatState combat, CombatSide side)
        {
            if (side != CombatSide.Player)
                return;

            foreach (Creature enemy in rule.Landed.ToList())
                await CreatureCmd.GainBlock(enemy, 3m, ValueProp.Unpowered, null);
        }

        public override void OnHit(CharmRule rule, Creature dealer)
        {
            rule.Landed.Add(dealer);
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
