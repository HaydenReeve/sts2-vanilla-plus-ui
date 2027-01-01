using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.ValueProps;

using Shouldly;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Forecast;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Ends the turn with another mod's relics, which only leave a mark while they may act in the round.
/// </summary>
public class ModdedRelicTests
{
    /// <summary>
    ///     The models the tests add to the game's own.
    /// </summary>
    public static IReadOnlyList<Type> Added { get; } =
    [
        typeof(Firework), typeof(Riffle), typeof(Whistle), typeof(Barb), typeof(Dynamo), typeof(Balm), typeof(Cairn),
        typeof(Splint), typeof(Tally), typeof(Leech), typeof(Vial), typeof(Backlash), typeof(Graft),
    ];

    /// <summary>
    ///     The relic hits every enemy as their turn ends, and never again.
    /// </summary>
    [GameFact]
    public void ARelicThatActsOnceIsForecastOnce()
    {
        using Fight fight = new(2);
        fight.GiveRelic(typeof(Firework));

        Check(fight.Play());
        fight.Enemies[0].CurrentHp.ShouldBe(40 - 3);

        Check(fight.EndTurn().Play());
        fight.Enemies[0].CurrentHp.ShouldBe(40 - 3);
    }

    /// <summary>
    ///     How much the relic heals goes by the HP that the enemy leaves you.
    /// </summary>
    [GameTheory]
    [InlineData(10, 80 - 10 + 1)]
    [InlineData(50, 80 - 50 + 4)]
    public void ARelicThatHealsAsTheEnemiesTurnEndsIsForecast(int damage, int hp)
    {
        using Fight fight = new(damage: damage);
        fight.GiveRelic(typeof(Balm));

        Check(fight.Play());

        fight.You.CurrentHp.ShouldBe(hp);
    }

    /// <summary>
    ///     The relic writes down that the enemy has hurt you, and looks at that as its turn ends.
    /// </summary>
    [GameTheory]
    [InlineData(0, 8)]
    [InlineData(10, 0)]
    public void ARelicThatRemembersAHitIsForecast(int damage, int block)
    {
        using Fight fight = new(damage: damage);
        fight.GiveRelic(typeof(Cairn)).EndTurn();

        BlockLeft(fight).ShouldBe(block);
        Check(fight.Play());
    }

    /// <summary>
    ///     Leech hurts you in an earlier pass of the turn's end than the relic that you got first, which
    ///     then goes by that.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Cairn), 1, 80 - 2 - 2)]
    [InlineData(typeof(Balm), 0, 80 - 2 + 1)]
    public void RelicsActInTheOrderOfTheHooks(Type relic, int turnsBefore, int hp)
    {
        using Fight fight = new(damage: 0);
        fight.GiveRelic(relic).GiveRelic(typeof(Leech));
        for (int i = 0; i < turnsBefore; i++)
            fight.EndTurn();

        BlockLeft(fight).ShouldBe(0);
        Check(fight.Play());
        fight.You.CurrentHp.ShouldBe(hp);
    }

    /// <summary>
    ///     Poison has gone down by one when the relic counts it.
    /// </summary>
    [GameFact]
    public void ARelicThatCountsAPowerSeesWhatTheRoundLeavesOfIt()
    {
        using Fight fight = new(damage: 0);
        fight.GiveRelic(typeof(Vial)).Give<PoisonPower>(fight.Enemies[0], 5);

        BlockLeft(fight).ShouldBe(5 - 1);
        Check(fight.Play());
    }

    /// <summary>
    ///     Bloodletting costs you HP, which the relic counts against you. A Strike doesn't.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad), false)]
    [InlineData(typeof(Bloodletting), true)]
    public void ACardThatARelicRemembersLeavesAMark(Type type, bool isMarked)
    {
        using Fight fight = new(damage: 0);
        fight.GiveRelic(typeof(Cairn)).EndTurn();

        CardModel card = fight.Add(PileType.Hand, type);
        Comparison comparison = fight.Play(card, fight.TargetFor(card));

        comparison.Refused.ShouldBeNull();
        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldBe(isMarked ? ["RELIC.CAIRN"] : []);
    }

    /// <summary>
    ///     One relic writes down a hit where the forecast doesn't look, and the other counts what the round
    ///     leaves in the hand.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(Splint), "RELIC.SPLINT")]
    [InlineData(typeof(Tally), "RELIC.TALLY")]
    public void ARelicThatGoesByWhatNobodyFollowsLeavesAMark(Type relic, string mark)
    {
        using Fight fight = new();
        fight.GiveRelic(relic).Add(PileType.Draw, typeof(DefendIronclad));

        fight.Play().Unread.ShouldBe([mark]);
    }

    /// <summary>
    ///     Your next hand comes after the forecast's end. Centennial Puzzle draws the moment you
    ///     are hurt.
    /// </summary>
    [GameTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARelicThatWaitsForAShuffleOnlyLeavesAMarkWhenSomethingDraws(bool isMarked)
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(Riffle)).Add(PileType.Draw, typeof(DefendIronclad));
        if (isMarked)
            fight.GiveRelic(typeof(CentennialPuzzle));

        Comparison comparison = fight.Play();

        comparison.Unread.ShouldBe(isMarked ? ["RELIC.RIFFLE"] : []);
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     Summoning gives Osty HP, and doesn't change an enemy.
    /// </summary>
    [GameFact]
    public void ARelicThatSummonsLeavesAMarkOnOsty()
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(Whistle)).SummonOsty(6);

        ForecastResult result = fight.Forecast()!;

        result.For(CreatureMap.IdOf(fight.Me.Osty!)).NotPreviewed.ShouldBe(["RELIC.WHISTLE"]);
        result.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed.ShouldBeEmpty();
    }

    /// <summary>
    ///     The orb hits as your turn ends, and the poison counts before the enemy moves.
    /// </summary>
    [GameFact]
    public void APowerThatARelicGivesForAnOrbsHitIsPartOfTheForecast()
    {
        using Fight fight = new();
        fight.AddOrb(typeof(LightningOrb), 1).GiveRelic(typeof(Barb));

        Comparison comparison = fight.Play();

        comparison.Unread.ShouldBeEmpty();
        comparison.Differences.ShouldBeEmpty();
        fight.Enemies[0].CurrentHp.ShouldBe(40 - 3 - 4);
    }

    /// <summary>
    ///     Thorns hits the enemy before its attack takes your HP, so at full HP there is nothing to heal.
    ///     The enemy attacks twice, and the second time there is.
    /// </summary>
    [GameTheory]
    [InlineData(80, 1, 80 - 10)]
    [InlineData(80, 2, 80 - 10 + 2 - 10)]
    [InlineData(50, 1, 50 + 2 - 10)]
    [InlineData(9, 1, 9 + 2 - 10)]
    public void ARelicThatHealsForThornsDoesSoBeforeTheHitLands(int hp, int hits, int left)
    {
        using Fight fight = new();
        fight.Attack(fight.Enemies[0], 10, hits).Give<ThornsPower>(fight.You, 3).GiveRelic(typeof(Graft));
        Fight.SetHp(fight.You, hp, 80);

        Check(fight.Play());
        fight.You.CurrentHp.ShouldBe(left);
    }

    /// <summary>
    ///     The relic calls the orb itself, and none of the game's commands.
    /// </summary>
    [GameFact]
    public void ARelicThatTriggersAnOrbLeavesAMark()
    {
        using Fight fight = new();
        fight.AddOrb(typeof(LightningOrb), 1).GiveRelic(typeof(Dynamo));

        ForecastResult result = fight.Forecast()!;

        result.For(CreatureMap.IdOf(fight.Enemies[0])).NotPreviewed.ShouldBe(["RELIC.DYNAMO"]);
    }

    private static int BlockLeft(Fight fight)
    {
        return fight.Forecast()!.Outcomes.Single().Ledger[CreatureMap.IdOf(fight.You)].Block;
    }

    private static void Check(Comparison comparison)
    {
        comparison.Refused.ShouldBeNull();
        comparison.Unread.ShouldBeEmpty();
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     Heals its owner by 2 % as the enemies' turn ends, or by 5 % below half of their HP.
    /// </summary>
    private sealed class Balm : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side != CombatSide.Enemy)
                return Task.CompletedTask;

            int healed = Share(Owner.Creature.MaxHp, Owner.Creature.CurrentHp);
            Flash();
            return CreatureCmd.Heal(Owner.Creature, healed);
        }

        private static int Share(int maxHp, int hp)
        {
            decimal percent = hp * 100m < maxHp * 50m ? 5m : 2m;
            return Math.Max(1, (int)Math.Floor(maxHp * percent / 100m));
        }
    }

    /// <summary>
    ///     Gives its owner 8 Block as the enemies' turn ends, unless they lost HP to a hit since the last
    ///     one.
    /// </summary>
    private sealed class Cairn : RelicModel
    {
        private bool hasTurn;
        private bool isHurt;

        public override RelicRarity Rarity => RelicRarity.Common;

        public override Task AfterDamageReceived(
            PlayerChoiceContext choiceContext,
            Creature target,
            DamageResult result,
            ValueProp props,
            Creature? dealer,
            CardModel? cardSource
        )
        {
            if (target == Owner.Creature && result.UnblockedDamage > 0)
                isHurt = true;

            return Task.CompletedTask;
        }

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side != CombatSide.Enemy)
                return;

            if (hasTurn && !isHurt)
                await CreatureCmd.GainBlock(Owner.Creature, 8m, ValueProp.Unpowered, null);

            hasTurn = true;
            isHurt = false;
        }
    }

    /// <summary>
    ///     Heals its owner by 3 as the enemies' turn ends, if they have lost HP in any way since the last
    ///     one.
    /// </summary>
    private sealed class Splint : RelicModel
    {
        private bool isHurt;

        public override RelicRarity Rarity => RelicRarity.Common;

        public override Task AfterCurrentHpChanged(Creature creature, decimal delta)
        {
            if (creature == Owner.Creature && delta < 0m)
                isHurt = true;

            return Task.CompletedTask;
        }

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side != CombatSide.Enemy || !isHurt)
                return;

            isHurt = false;
            await CreatureCmd.Heal(Owner.Creature, 3m);
        }
    }

    /// <summary>
    ///     Costs its owner 2 HP before anything else as the enemies' turn ends.
    /// </summary>
    private sealed class Leech : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task BeforeSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == CombatSide.Enemy)
            {
                await CreatureCmd.Damage(
                    choiceContext,
                    Owner.Creature,
                    2m,
                    ValueProp.Unblockable | ValueProp.Unpowered,
                    null,
                    null
                );
            }
        }
    }

    /// <summary>
    ///     Gives its owner 1 Block for each Poison on an enemy as the enemies' turn ends.
    /// </summary>
    private sealed class Vial : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            int poison = Owner.Creature.CombatState!.Enemies.Where(e => e.IsAlive).Sum(e => e.GetPowerAmount<PoisonPower>());
            if (side == CombatSide.Enemy && poison > 0)
                await CreatureCmd.GainBlock(Owner.Creature, poison, ValueProp.Unpowered, null);
        }
    }

    /// <summary>
    ///     Heals its owner by 1 for each card in their hand as the enemies' turn ends.
    /// </summary>
    private sealed class Tally : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == CombatSide.Enemy)
                await CreatureCmd.Heal(Owner.Creature, PileType.Hand.GetPile(Owner).Cards.Count);
        }
    }

    /// <summary>
    ///     Hits every enemy for 3 at the end of one of their turns in each fight.
    /// </summary>
    private sealed class Firework : RelicModel
    {
        private bool isSpent;

        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterSideTurnEndLate(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (isSpent || side != CombatSide.Enemy)
                return;

            isSpent = true;
            foreach (Creature enemy in Owner.Creature.CombatState!.Enemies.ToList())
                await CreatureCmd.Damage(choiceContext, enemy, 3m, ValueProp.Unpowered, Owner.Creature, null, null);
        }
    }

    /// <summary>
    ///     Hits its owner with an attack as the enemies' turn ends.
    /// </summary>
    internal sealed class Backlash : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == CombatSide.Enemy)
                await CreatureCmd.Damage(choiceContext, Owner.Creature, 10m, ValueProp.Move, null, null);
        }
    }

    /// <summary>
    ///     Summons 2 as the enemies' turn ends.
    /// </summary>
    private sealed class Whistle : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterSideTurnEnd(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side == CombatSide.Enemy)
                await OstyCmd.Summon(choiceContext, Owner, 2m, this);
        }
    }

    /// <summary>
    ///     Gives 4 Poison to each enemy that its owner takes HP from.
    /// </summary>
    private sealed class Barb : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterDamageGiven(
            PlayerChoiceContext choiceContext,
            Creature? dealer,
            DamageResult result,
            ValueProp props,
            Creature target,
            CardModel? cardSource
        )
        {
            if (dealer == Owner.Creature && target.Side == CombatSide.Enemy && result.UnblockedDamage > 0)
                await PowerCmd.Apply<PoisonPower>(choiceContext, target, 4m, Owner.Creature, null);
        }
    }

    /// <summary>
    ///     Heals its owner by 2 each time they take HP from an enemy.
    /// </summary>
    internal sealed class Graft : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterDamageGiven(
            PlayerChoiceContext choiceContext,
            Creature? dealer,
            DamageResult result,
            ValueProp props,
            Creature target,
            CardModel? cardSource
        )
        {
            if (dealer == Owner.Creature && target.Side == CombatSide.Enemy && result.UnblockedDamage > 0)
                await CreatureCmd.Heal(Owner.Creature, 2m);
        }
    }

    /// <summary>
    ///     Triggers each of its owner's orbs once more as the turn ends.
    /// </summary>
    private sealed class Dynamo : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task BeforeSideTurnEndEarly(
            PlayerChoiceContext choiceContext,
            CombatSide side,
            IEnumerable<Creature> participants
        )
        {
            if (side != CombatSide.Player)
                return;

            foreach (OrbModel orb in Owner.PlayerCombatState!.OrbQueue.Orbs.ToList())
                await orb.TriggerPassive(choiceContext, null);
        }
    }

    /// <summary>
    ///     Hits every enemy for 3 when its owner shuffles.
    /// </summary>
    private sealed class Riffle : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterShuffle(PlayerChoiceContext choiceContext, Player shuffler)
        {
            if (shuffler != Owner)
                return;

            foreach (Creature enemy in shuffler.Creature.CombatState!.Enemies.ToList())
                await CreatureCmd.Damage(choiceContext, enemy, 3m, ValueProp.Unpowered, shuffler.Creature, null, null);
        }
    }
}
