using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Reports;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     Checks that the mod writes exactly the three files that the service tests its side with. The
///     service has its own copy of each, and drops every field that isn't in them. So a new field goes
///     into the service first.
/// </summary>
public class ReportFormatTests
{
    [Fact]
    public void AReportWithEveryFieldIsTheOneThatTheServiceKnows()
    {
        ReportedState state = new(41, 75, 3)
        {
            Powers = new Dictionary<string, int> { ["POWER.CONSTRICT_POWER"] = 3, ["HP lost this turn"] = 2 },
            Orbs = [new ReportedOrb("ORB.DARK_ORB", 6m, 12.5m)],
        };
        MismatchReport report = new()
        {
            ModVersion = "0.1.2",
            GameVersion = "v0.115.0",
            Verdict = MismatchVerdict.BlockMismatch,
            Truncated = true,
            FightEnded = true,
            Round = 2,
            PlayerCount = 2,
            IsMultiplayer = true,
            EncounterId = "ENCOUNTER.NIBBITS",
            GameplayMods = [new ReportedMod("SomeMod", "1.2.3-beta+4")],
            Creatures =
            [
                new ReportedCreature("CHARACTER.DEFECT", 0, Side.Player)
                {
                    Owner = 1,
                    Before = state,
                    Relics = ["RELIC.CRACKED_CORE"],
                    Move = "NOTHING",
                    Planned = [new ReportedIntent("SingleAttackIntent", 8.5m, 1)],
                    Shown = [new ReportedIntent("SingleAttackIntent", 8m, 2)],
                    Forecast = [new ReportedOutcome(33, 0, 1d / 3d)],
                    NotPreviewed = ["RELIC.UNKNOWN"],
                    Receipt =
                    [
                        new ReportedLine(ReceiptMoment.EnemyActions, ReceiptEvent.Hit, "ATTACK", 8)
                        {
                            Dealer = 1,
                            Times = 2,
                            Modifiers = [new Modifier("POWER.VULNERABLE_POWER", 50)],
                            HpModifiers = [new Modifier("RELIC.TUNGSTEN_ROD", -1)],
                            HpAfter = 33,
                            BlockAfter = 1,
                            Chance = 0.5d,
                        },
                    ],
                    After = state with { Hp = 30 },
                    Fits = false,
                },
                new ReportedCreature("MONSTER.NIBBIT", 1, Side.Enemy) { After = new ReportedState(1, 2, 0) },
            ],
            History =
            [
                new ReportedEvent("DamageReceived", 0)
                {
                    By = 1, Model = "CARD.STRIKE", Amount = 3m, Blocked = 2,
                },
            ],
        };

        report.ToJson().ShouldBe(Read("every-field.json"));
    }

    [Fact]
    public void ACountIsTheOneThatTheServiceKnows()
    {
        FightCount count = new() { ModVersion = "0.1.2", GameVersion = "v0.115.0", MissingRounds = 2 };
        for (int i = 0; i < 12; i++)
            count = count.With(true, ["RELIC.CHARONS_ASHES"]);

        for (int i = 0; i < 7; i++)
            count = count.With(true, ["POWER.HAILSTORM_POWER"]);

        count.With(true, []).With(false, []).ToJson().ShouldBe(Read("every-count.json"));
    }

    [Fact]
    public void AnErrorIsTheOneThatTheServiceKnows()
    {
        ErrorReport error = new()
        {
            ModVersion = "0.1.2",
            GameVersion = "v0.115.0",
            Effect = ErrorEffect.SwitchedOff,
            During = "Tick",
            Errors = ["System.InvalidOperationException", "System.Collections.Generic.KeyNotFoundException"],
            Stack =
            [
                "System.Collections.Generic.Dictionary`2.get_Item+23",
                "VanillaPlusUI.Display.Art+<>c__DisplayClass12_0.<ModelIcon>g__Load|3+31",
                "VanillaPlusUI.Core.StandIn.<System.Collections.Generic.IDictionary<TKey,TValue>.Add>b__0",
                "mod:SomeMod", "unknown",
            ],
        };

        error.ToJson().ShouldBe(Read("every-error.json"));
    }

    /// <summary>
    ///     The service would drop a field that these files lack, without an error.
    /// </summary>
    [Fact]
    public void TheFilesHaveEveryFieldThatTheModCanWrite()
    {
        string known = Read("every-field.json") + Read("every-count.json") + Read("every-error.json");

        typeof(MismatchReport)
            .Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(MismatchReport).Namespace && t.GetMethod("<Clone>$") is not null)
            .Append(typeof(Modifier))
            .SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            .Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name))
            .Where(name => !known.Contains($"\"{name}\":"))
            .ShouldBeEmpty();
    }

    private static string Read(string file)
    {
        return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Reports", file)).TrimEnd();
    }
}
