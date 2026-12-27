using System;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using Shouldly;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast;

using Xunit;
using Xunit.Abstractions;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays every card in the game in several fights. Each one either has no preview or a right one.
/// </summary>
public class CardTests
{
    private readonly ITestOutputHelper output;

    public CardTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [GameTheory]
    [InlineData("two enemies", 1)]
    [InlineData("powers that change damage and block", 1)]
    [InlineData("one enemy close to death", 1)]
    [InlineData("powers that stop damage", 1)]
    [InlineData("another player", 2)]
    [InlineData("orbs", 1)]
    [InlineData("Osty", 1)]
    [InlineData("cards played this turn", 1)]
    [InlineData("upgraded cards", 1)]
    [InlineData("powers that answer another", 1)]
    public void EveryPreviewIsRight(string scene, int players)
    {
        Sweep.Check(
            output,
            440,
            Models.All<CardModel>(),
            type =>
            {
                using Fight fight = new(scene == "one enemy close to death" ? 1 : 2, 12, players);
                SetUp(fight, scene);
                CardModel card = fight.Add(PileType.Hand, type);

                if (scene == "upgraded cards")
                {
                    if (!card.IsUpgradable)
                        return null;

                    card.UpgradeInternal();
                    card.FinalizeUpgradeInternal();
                }

                return fight.TryPlay(card);
            }
        );
    }

    /// <summary>
    ///     Particle Wall gives 9 block and comes back to your hand. As the turn ends, Cloak Clasp gives 1
    ///     block for each card there, and Regret takes 1 HP for each.
    /// </summary>
    [GameTheory]
    [InlineData(true, 80)]
    [InlineData(false, 77)]
    public void ACardThatComesBackCountsAsPartOfTheHand(bool hasClasp, int hp)
    {
        using Fight fight = new();
        fight.Me.PlayerCombatState!.GainStars(2);
        CardModel card = fight.Add(PileType.Hand, typeof(ParticleWall));
        if (hasClasp)
            _ = fight.GiveRelic(typeof(CloakClasp));
        else
            _ = fight.Add(PileType.Hand, typeof(Regret));

        Comparison comparison = fight.TryPlay(card)!;

        Assert.Null(comparison.Refused);
        Assert.Empty(comparison.Differences);
        Assert.Equal(hp, fight.You.CurrentHp);
    }

    /// <summary>
    ///     Pen Nib counts your attacks, and doubles only the tenth. The attacks on either side of it
    ///     change what it says of a later hit.
    /// </summary>
    [GameTheory]
    [InlineData(0, 34, false)]
    [InlineData(7, 34, false)]
    [InlineData(8, 40, true)]
    [InlineData(9, 40, true)]
    public void AnAttackThatPenNibCountsHasAPreviewUntilTheNinth(int attacks, int hp, bool isRefused)
    {
        using Fight fight = new();
        fight.GiveRelic(typeof(PenNib));
        AccessTools.PropertySetter(typeof(PenNib), nameof(PenNib.AttacksPlayed)).Invoke(fight.Me.Relics[^1], [attacks]);

        Comparison comparison = fight.Play(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);

        (comparison.Refused is not null).ShouldBe(isRefused);
        comparison.Differences.ShouldBeEmpty();
        fight.Enemies[0].CurrentHp.ShouldBe(hp);
    }

    /// <summary>
    ///     Plays each card of a character's own, and of the deck they start with, beside that deck and the
    ///     relic that comes with it.
    /// </summary>
    [GameTheory]
    [InlineData(nameof(Ironclad), 62)]
    [InlineData(nameof(Silent), 64)]
    [InlineData(nameof(Defect), 64)]
    [InlineData(nameof(Regent), 70)]
    [InlineData(nameof(Necrobinder), 66)]
    [InlineData(nameof(Fool), 36)]
    public void EveryCardOfACharacter(string name, int minimum)
    {
        Type character = Models.All<CharacterModel>().Single(c => c.Name == name);
        Headless.Start();
        CharacterModel model = ModelDb.GetById<CharacterModel>(ModelDb.GetId(character));
        Sweep.Check(
            output,
            minimum,
            model
                .StartingDeck.Concat(model.CardPool.AllCards)
                .Select(c => c.GetType())
                .Distinct()
                .OrderBy(c => c.Name, StringComparer.Ordinal),
            type =>
            {
                using Fight fight = new(2, 12, 1, character);
                fight.Me.PlayerCombatState!.GainStars(10);
                return fight.TryPlay(fight.Add(PileType.Hand, type));
            }
        );
    }

    /// <summary>
    ///     With one enemy left, a card that picks an enemy at random can only pick that one. Osty, a
    ///     status card, and stars give each card something to hit with.
    /// </summary>
    [GameFact]
    public void ARandomTargetIsCertainWithOneEnemy()
    {
        Headless.Start();
        Sweep.Check(
            output,
            8,
            Models
                .All<CardModel>()
                .Where(t => ModelDb.GetById<CardModel>(ModelDb.GetId(t)).TargetType == TargetType.RandomEnemy),
            type =>
            {
                using Fight fight = new();
                fight.SummonOsty(6);
                fight.Me.PlayerCombatState!.GainStars(3);
                fight.Add(PileType.Draw, typeof(Slimed));
                fight.Add(PileType.Discard, typeof(StrikeIronclad));
                return fight.TryPlay(fight.Add(PileType.Hand, type));
            }
        );
    }

    /// <summary>
    ///     Among three enemies, each hit of Stardust picks its own. The forecast has the odds for each,
    ///     and the total has your Strength in it.
    /// </summary>
    [GameFact]
    public void RandomHitsAmongSeveralEnemiesHaveOddsAndATotal()
    {
        using Fight fight = new(3);
        fight.Me.PlayerCombatState!.GainStars(5);
        fight.Give<StrengthPower>(fight.You, 1);
        foreach (Creature enemy in fight.Enemies)
            Fight.SetHp(enemy, 100, 100);

        ForecastRun run = fight.Preview(fight.Add(PileType.Hand, typeof(Stardust)));

        run.RandomHits!.Text.ShouldBe("6x5 (30)");

        foreach (Creature enemy in fight.Enemies)
        {
            CreatureForecast forecast = run.Result!.For(CreatureMap.IdOf(enemy));
            forecast.Likely.Select(o => o.Loss).Order().ShouldBe([6, 12]);
            forecast.Outcomes.Single(o => o.Loss == 0).Chance.ShouldBe(Math.Pow(2d / 3d, 5), 1e-6);
        }
    }

    /// <summary>
    ///     The Test Subject dies in your turn and comes back in its own, so the fight goes on without a
    ///     living enemy.
    /// </summary>
    [GameFact]
    public void ACardStillWorksWhileTheOnlyEnemyIsDead()
    {
        using Fight fight = new(typeof(TestSubjectBoss));
        Fight.SetHp(fight.Enemies[0], 1, 100);
        fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), fight.Enemies[0]);

        Comparison comparison = fight.TryPlay(fight.Add(PileType.Hand, typeof(DefendIronclad)))!;

        Assert.Null(comparison.Refused);
        Assert.Empty(comparison.Differences);
    }

    /// <summary>
    ///     These enemies hold a power that answers only their own attacks.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(SuckPower))]
    [InlineData(typeof(PainfulStabsPower))]
    [InlineData(typeof(ImbalancedPower))]
    [InlineData(typeof(PaperCutsPower))]
    public void AStrikeHasAPreviewAgainstAPowerOfTheEnemysOwnAttacks(Type power)
    {
        using Fight fight = new();
        fight.Give(fight.Enemies[0], power, 1);

        Comparison comparison = fight.TryPlay(fight.Add(PileType.Hand, typeof(StrikeIronclad)))!;

        comparison.Refused.ShouldBeNull();
        comparison.Unread.ShouldBeEmpty();
        comparison.Differences.ShouldBeEmpty();
    }

    /// <summary>
    ///     The damage of Thorns is the enemy's, and your block stops all of it, which stuns this one.
    /// </summary>
    [GameFact]
    public void AStrikeThatThornsAnswersIsNotTheOnlyOneToDealDamage()
    {
        using Fight fight = new();
        fight.You.GainBlockInternal(5);
        fight.Give<ImbalancedPower>(fight.Enemies[0], 1).Give<ThornsPower>(fight.Enemies[0], 3);

        fight.TryPlay(fight.Add(PileType.Hand, typeof(StrikeIronclad)))!.Refused.ShouldBe("CARD.STRIKE_IRONCLAD");
    }

    private static void SetUp(Fight fight, string scene)
    {
        foreach (Type card in new[] { typeof(DefendIronclad), typeof(Bash), typeof(StrikeIronclad) })
            fight.Add(PileType.Hand, card);

        foreach (Type card in new[]
                 {
                     typeof(StrikeIronclad), typeof(DefendIronclad), typeof(ShrugItOff), typeof(Inflame),
                     typeof(Bash), typeof(DefendIronclad), typeof(StrikeIronclad),
                 })
            fight.Add(PileType.Draw, card);

        fight.Me.PlayerCombatState!.GainStars(10);
        fight.Add(PileType.Discard, typeof(Anger));
        fight.Add(PileType.Discard, typeof(DefendIronclad));
        fight.Add(PileType.Exhaust, typeof(StrikeIronclad));

        Creature you = fight.You;
        Creature first = fight.Enemies[0];
        Creature last = fight.Enemies[^1];

        switch (scene)
        {
            case "powers that change damage and block":
                fight
                    .Give<StrengthPower>(you, 2)
                    .Give<DexterityPower>(you, 1)
                    .Give<FrailPower>(you, 2)
                    .Give<WeakPower>(you, 1);
                fight.Give<VulnerablePower>(first, 1).Give<ArtifactPower>(last, 1);
                you.GainBlockInternal(7);
                first.GainBlockInternal(4);
                break;

            case "one enemy close to death":
                fight.Give<PoisonPower>(first, 3);
                Fight.SetHp(first, 9, 40);
                Fight.SetHp(you, 35, 80);
                break;

            case "powers that stop damage":
                fight.Give<IntangiblePower>(first, 1).Give<BufferPower>(last, 1).Give<MinionPower>(last, 1);
                fight.Give<IntangiblePower>(you, 1).Give<StrengthPower>(you, -3).Give<DexterityPower>(you, -2);
                Fight.SetHp(first, 3, 40);
                break;

            case "powers that answer another":
                fight.Give<ShroudPower>(you, 4).Give<SleightOfFleshPower>(you, 13);
                break;

            case "orbs":
                fight.AddOrb(typeof(FrostOrb), 3).AddOrb(typeof(LightningOrb), 3);
                fight.Give<FocusPower>(you, 1);
                break;

            case "Osty":
                fight.SummonOsty(6);
                break;

            case "cards played this turn":
                fight.PlayNow(fight.Add(PileType.Hand, typeof(StrikeIronclad)), first);
                fight.PlayNow(fight.Add(PileType.Hand, typeof(DefendIronclad)), null);
                break;
        }
    }
}
