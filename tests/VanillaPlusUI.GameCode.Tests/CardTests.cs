using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;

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
    public void EveryPreviewIsRight(string scene, int players)
    {
        List<string> wrong = [];
        int previewed = 0;
        int refused = 0;

        foreach (Type type in Models.All<CardModel>())
        {
            using Fight fight = new(scene == "one enemy close to death" ? 1 : 2, 12, players);
            SetUp(fight, scene);
            CardModel card = fight.Add(PileType.Hand, type);

            if (scene == "upgraded cards")
            {
                if (!card.IsUpgradable)
                    continue;

                card.UpgradeInternal();
                card.FinalizeUpgradeInternal();
            }

            Creature? target = card.TargetType switch
            {
                TargetType.AnyEnemy => fight.Enemies[0],
                TargetType.AnyAlly => fight.Others.FirstOrDefault(),
                _ => null,
            };

            if (!card.CanPlayTargeting(target))
            {
                output.WriteLine($"{card.Pool.Title} {type.Name}: unplayable");
                continue;
            }

            Comparison comparison;

            try
            {
                comparison = fight.Play(card, target);
            }
            catch (GameStoppedException e)
            {
                output.WriteLine($"{type.Name}: the game stopped, {e.Message.Split('\n')[0]}");
                continue;
            }
            catch (Exception e)
            {
                wrong.Add($"{type.Name}: {e.Message}");
                continue;
            }

            if (comparison.Refused is null)
                previewed++;
            else
                refused++;

            output.WriteLine(
                $"{card.Pool.Title} {type.Name}: {(comparison.Refused is null ? "previewed" : "not previewed")} {string.Join(", ", comparison.Unread)}"
            );
            wrong.AddRange(comparison.Differences.Select(d => $"{type.Name} {d}"));
        }

        output.WriteLine($"{previewed} previewed, {refused} not");
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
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
