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
        typeof(Firework), typeof(Riffle), typeof(Whistle), typeof(Barb), typeof(Dynamo),
    ];

    /// <summary>
    ///     The relic hits every enemy as your next turn starts, and never again.
    /// </summary>
    [GameFact]
    public void ARelicThatHasDoneItsPartLeavesNoMark()
    {
        using Fight fight = new(2);
        fight.GiveRelic(typeof(Firework));

        fight.Play().Unread.ShouldBe(["RELIC.FIREWORK"]);

        Comparison second = fight.EndTurn().Play();
        second.Unread.ShouldBeEmpty();
        second.Differences.ShouldBeEmpty();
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
