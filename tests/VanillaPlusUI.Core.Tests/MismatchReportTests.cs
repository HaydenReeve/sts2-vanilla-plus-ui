using System.Collections.Generic;
using System.Linq;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Reports;
using VanillaPlusUI.Core.Rounds;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     What a report says of a round that the forecast got wrong.
/// </summary>
public class MismatchReportTests
{
    private const string ENEMY = "MONSTER.NIBBIT";

    private static readonly CreatureId enemy = new(2);

    /// <summary>
    ///     Whoever reads a report depends on each of these names. A name that changes its meaning or goes
    ///     away needs a new schema version.
    /// </summary>
    [Fact]
    public void AReportIsOneLineWithTheNamesThatItsReaderKnows()
    {
        MismatchReport report = new()
        {
            ModVersion = "0.1.2",
            GameVersion = "v0.115.0",
            Verdict = MismatchVerdict.BlockMismatch,
            FightEnded = true,
            Round = 3,
            PlayerCount = 2,
            IsMultiplayer = true,
            EncounterId = "ENCOUNTER.NIBBITS",
            GameplayMods = [new ReportedMod("SomeMod", "1.2.3")],
            Creatures =
            [
                new ReportedCreature(ENEMY, 2, Side.Enemy)
                {
                    Before
                        = new ReportedState(12, 40, 0)
                        {
                            Powers = new Dictionary<string, int> { ["POWER.WEAK"] = 1 },
                        },
                    Move = "BITE",
                    Planned = [new ReportedIntent("SingleAttackIntent", 6m, 1)],
                    Forecast = [new ReportedOutcome(12, 0, 1d)],
                    Receipt = [new ReportedLine(ReceiptMoment.EnemyActions, ReceiptEvent.Hit, "ATTACK", 6)],
                    After = new ReportedState(9, 40, 0),
                    Fits = false,
                },
            ],
            History =
            [
                new ReportedEvent("DamageReceived", 2)
                {
                    By = 1, Model = "CARD.STRIKE", Amount = 3m, Blocked = 0,
                },
            ],
        };

        report
            .ToJson()
            .ShouldBe(
                """
                {"schemaVersion":1,"modVersion":"0.1.2","gameVersion":"v0.115.0","verdict":"blockMismatch","truncated":false,"fightEnded":true,"round":3,"playerCount":2,"isMultiplayer":true,"encounterId":"ENCOUNTER.NIBBITS","hasUnmarkedMismatch":true,"gameplayMods":[{"id":"SomeMod","version":"1.2.3"}],"creatures":[{"model":"MONSTER.NIBBIT","slot":2,"side":"enemy","before":{"hp":12,"maxHp":40,"block":0,"powers":{"POWER.WEAK":1}},"move":"BITE","planned":[{"kind":"SingleAttackIntent","damage":6,"hits":1}],"forecast":[{"hp":12,"block":0,"chance":1}],"receipt":[{"moment":"enemyActions","event":"hit","source":"ATTACK","amount":6,"hpAfter":0,"blockAfter":0}],"after":{"hp":9,"maxHp":40,"block":0},"fits":false}],"history":[{"kind":"DamageReceived","slot":2,"by":1,"model":"CARD.STRIKE","amount":3,"blocked":0}]}
                """
            );
    }

    /// <summary>
    ///     Each letter is a creature. One in capitals doesn't fit, one with a <c>?</c> is marked, and one
    ///     in brackets wasn't compared.
    /// </summary>
    [Theory]
    [InlineData("A b", true)]
    [InlineData("A? b", false)]
    [InlineData("A? B", true)]
    [InlineData("A b?", true)]
    // Each fits by itself, and no outcome fits both together.
    [InlineData("a b", true)]
    [InlineData("a? b", false)]
    // A mark on a creature that wasn't compared doesn't count.
    [InlineData("a (b?)", true)]
    public void AMismatchIsMarkedOnlyWhenAQuestionMarkCoversIt(string creatures, bool isUnmarked)
    {
        MismatchReport report = new()
        {
            Verdict = MismatchVerdict.Mismatch,
            Round = 1,
            PlayerCount = 1,
            Creatures = creatures.Split(' ').Select(Creature).ToList(),
        };

        report.HasUnmarkedMismatch.ShouldBe(isUnmarked);

        static ReportedCreature Creature(string text)
        {
            return new ReportedCreature(ENEMY, 1, Side.Enemy)
            {
                After = new ReportedState(1, 1, 0),
                NotPreviewed = text.Contains('?') ? ["RELIC.UNKNOWN"] : null,
                Fits = text[0] == '(' ? null : char.IsLower(text[0]),
            };
        }
    }

    [Fact]
    public void TheForecastOfACreatureIsItsLikeliestOutcomesAndItsReceipt()
    {
        const int WAYS = ReportedCreature.MOST_OUTCOMES + 2;
        List<Branch> outcomes = Enumerable
            .Range(1, WAYS)
            .Select(hp => new Branch(new Ledger([new CreatureState(enemy, Side.Enemy, hp, 40)]), hp / 55d))
            .ToList();
        ReceiptLine hit = new(ReceiptMoment.EnemyTurnStart, ReceiptEvent.Hit, "POWER.POISON", 3)
        {
            HpAfter = 1, Chance = 0.5d, Times = 2,
        };
        ForecastResult forecast = new(
            outcomes,
            false,
            new Dictionary<CreatureId, CreatureForecast>
            {
                [enemy] = new([new HpOutcome(WAYS, 1d, [])]) { NotPreviewed = ["RELIC.UNKNOWN"] },
            }
        ) { Receipts = new Dictionary<CreatureId, Receipt> { [enemy] = new(7, 0, [hit]) } };

        ReportedCreature creature
            = new ReportedCreature(ENEMY, enemy.Value, Side.Enemy) { After = new ReportedState(1, 40, 0) }.With(
                forecast
            );

        creature.Forecast!.Select(o => o.Hp).ShouldBe(Enumerable.Range(3, ReportedCreature.MOST_OUTCOMES).Reverse());
        creature.NotPreviewed.ShouldBe(["RELIC.UNKNOWN"]);
        creature
            .Receipt.ShouldHaveSingleItem()
            .ShouldBe(
                new ReportedLine(ReceiptMoment.EnemyTurnStart, ReceiptEvent.Hit, "POWER.POISON", 3)
                {
                    HpAfter = 1, Chance = 0.5d, Times = 2,
                }
            );
    }

    [Fact]
    public void AStateLeavesOutWhatACreatureDoesNotHave()
    {
        CreatureState state = new(new CreatureId(1), Side.Player, 50, 80, 5);

        ReportedState.Of(state).ShouldBe(new ReportedState(50, 80, 5));

        Orb orb = new("ORB.LIGHTNING_ORB", OrbKind.HitRandom, 3m, 8m, new object());
        ReportedState held
            = ReportedState.Of(state.WithPowerDelta("POWER.WEAK", 2) with { Orbs = new OrbRow([orb], 3) });
        held.Powers.ShouldBe([new KeyValuePair<string, int>("POWER.WEAK", 2)]);
        held.Orbs.ShouldBe([new ReportedOrb("ORB.LIGHTNING_ORB", 3m, 8m)]);
    }
}
