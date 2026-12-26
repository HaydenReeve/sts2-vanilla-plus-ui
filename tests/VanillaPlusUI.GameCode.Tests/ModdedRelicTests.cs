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
        typeof(Splint), typeof(Tally), typeof(Leech), typeof(Vial),
    ];

    /// <summary>
    ///     The relic hits every enemy as your next turn starts, and never again.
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
    public void ARelicThatHealsAsTheNextTurnStartsIsForecast(int damage, int hp)
    {
        using Fight fight = new(damage: damage);
        fight.GiveRelic(typeof(Balm));

        Check(fight.Play());

        fight.You.CurrentHp.ShouldBe(hp);
    }

    /// <summary>
    ///     The relic writes down that the enemy has hurt you, and looks at that as your next turn starts.
    /// </summary>
    [GameTheory]
    [InlineData(0, 8)]
    [InlineData(10, 0)]
    public void ARelicThatRemembersAHitIsForecast(int damage, int block)
    {
        using Fight fight = new(damage: damage);
        fight.GiveRelic(typeof(Cairn)).EndTurn();

        Check(fight.Play());

        fight.You.Block.ShouldBe(block);
    }

    /// <summary>
    ///     Leech hurts you in an earlier pass of the turn's start than the relic that you got first, which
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

        Check(fight.Play());

        fight.You.CurrentHp.ShouldBe(hp);
        fight.You.Block.ShouldBe(0);
    }

    /// <summary>
    ///     Noxious Fumes gives 2 Poison right before the relic counts it.
    /// </summary>
    [GameFact]
    public void ARelicThatCountsAPowerSeesWhatIsGivenJustBefore()
    {
        using Fight fight = new(damage: 0);
        fight.GiveRelic(typeof(Vial)).Give<PoisonPower>(fight.Enemies[0], 5).Give<NoxiousFumesPower>(fight.You, 2);

        Check(fight.Play());

        fight.You.Block.ShouldBe(5 - 1 + 2);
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
    ///     One relic writes down a hit where the forecast doesn't look, and the other counts a hand that
    ///     isn't there yet.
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
    ///     A hand never needs more than ten cards.
    /// </summary>
    [GameTheory]
    [InlineData(4, true)]
    [InlineData(12, false)]
    public void ARelicThatWaitsForAShuffleOnlyLeavesAMarkWhenOneMayCome(int cards, bool isMarked)
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(Riffle));
        for (int i = 0; i < cards; i++)
            fight.Add(PileType.Draw, typeof(DefendIronclad));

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

    private static void Check(Comparison comparison)
    {
        comparison.Refused.ShouldBeNull();
        comparison.Unread.ShouldBeEmpty();
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     Heals its owner by 2 % as their turn starts, or by 5 % below half of their HP.
    /// </summary>
    private sealed class Balm : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
        {
            if (player != Owner)
                return Task.CompletedTask;

            int healed = Share(player.Creature.MaxHp, player.Creature.CurrentHp);
            Flash();
            return CreatureCmd.Heal(player.Creature, healed);
        }

        private static int Share(int maxHp, int hp)
        {
            decimal percent = hp * 100m < maxHp * 50m ? 5m : 2m;
            return Math.Max(1, (int)Math.Floor(maxHp * percent / 100m));
        }
    }

    /// <summary>
    ///     Gives its owner 8 Block as their turn starts, unless they lost HP to a hit since the last one.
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

        public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
        {
            if (player != Owner)
                return;

            if (hasTurn && !isHurt)
                await CreatureCmd.GainBlock(player.Creature, 8m, ValueProp.Unpowered, null);

            hasTurn = true;
            isHurt = false;
        }
    }

    /// <summary>
    ///     Heals its owner by 3 as their turn starts, if they have lost HP in any way since the last one.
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

        public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
        {
            if (player != Owner || !isHurt)
                return;

            isHurt = false;
            await CreatureCmd.Heal(player.Creature, 3m);
        }
    }

    /// <summary>
    ///     Costs its owner 2 HP before anything else as their turn starts.
    /// </summary>
    private sealed class Leech : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterPlayerTurnStartEarly(PlayerChoiceContext choiceContext, Player player)
        {
            if (player == Owner)
            {
                await CreatureCmd.Damage(
                    choiceContext,
                    player.Creature,
                    2m,
                    ValueProp.Unblockable | ValueProp.Unpowered,
                    null,
                    null
                );
            }
        }
    }

    /// <summary>
    ///     Gives its owner 1 Block for each Poison on an enemy as their turn starts.
    /// </summary>
    private sealed class Vial : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterSideTurnStart(
            CombatSide side,
            IReadOnlyList<Creature> participants,
            ICombatState combatState
        )
        {
            int poison = combatState.Enemies.Where(e => e.IsAlive).Sum(e => e.GetPowerAmount<PoisonPower>());
            if (side == CombatSide.Player && poison > 0)
                await CreatureCmd.GainBlock(Owner.Creature, poison, ValueProp.Unpowered, null);
        }
    }

    /// <summary>
    ///     Heals its owner by 1 for each card in the hand that they start a turn with.
    /// </summary>
    private sealed class Tally : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
        {
            if (player == Owner)
                await CreatureCmd.Heal(player.Creature, PileType.Hand.GetPile(player).Cards.Count);
        }
    }

    /// <summary>
    ///     Hits every enemy for 3 at the start of one turn in each fight.
    /// </summary>
    private sealed class Firework : RelicModel
    {
        private bool isSpent;

        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterPlayerTurnStartLate(PlayerChoiceContext choiceContext, Player player)
        {
            if (isSpent || player != Owner)
                return;

            isSpent = true;
            foreach (Creature enemy in player.Creature.CombatState!.Enemies.ToList())
                await CreatureCmd.Damage(choiceContext, enemy, 3m, ValueProp.Unpowered, player.Creature, null, null);
        }
    }

    /// <summary>
    ///     Summons 2 as its owner's turn starts.
    /// </summary>
    private sealed class Whistle : RelicModel
    {
        public override RelicRarity Rarity => RelicRarity.Common;

        public override async Task AfterPlayerTurnStart(PlayerChoiceContext choiceContext, Player player)
        {
            if (player == Owner)
                await OstyCmd.Summon(choiceContext, player, 2m, this);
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
