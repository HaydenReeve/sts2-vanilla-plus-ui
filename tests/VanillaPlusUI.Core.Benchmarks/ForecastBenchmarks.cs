using System;
using System.Collections.Generic;
using System.Linq;

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Tests;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Benchmarks;

/// <summary>
///     Times one whole forecast, as the display uses it: the round, then every creature's summary.
/// </summary>
[MemoryDiagnoser]
public class ForecastBenchmarks
{
    private static readonly RoundStep[] round = Enum.GetValues<RoundStep>();

    private List<IEffectReader> readers = null!;
    private ForecastRunner runner = null!;
    private Ledger start = null!;

    /// <summary>The fight to forecast.</summary>
    [Params(Fight.Small, Fight.Large, Fight.Branching, Fight.Capped, Fight.ManySources)]
    // BenchmarkDotNet sets it by reflection.
    // ReSharper disable once UnusedAutoPropertyAccessor.Global
    public Fight Fight { get; set; }

    /// <summary>Runs the benchmarks.</summary>
    public static void Main(string[] args)
    {
        BenchmarkSwitcher.FromTypes([typeof(ForecastBenchmarks)]).Run(args);
    }

    /// <summary>Builds the fight.</summary>
    [GlobalSetup]
    public void Setup()
    {
        (int players, int enemies, int hits) = Fight switch
        {
            Fight.Small => (1, 1, 1),
            Fight.Large => (3, 5, 3),
            _ => (1, 5, 1),
        };
        List<CreatureState> creatures = new();
        readers = new List<IEffectReader>();

        for (int player = 1; player <= players; player++)
        {
            CreatureId id = new(player);
            creatures.Add(
                new CreatureState(id, Side.Player, 70, 75, 12)
                    .WithPowerDelta("POWER.STRENGTH_POWER", 2)
                    .WithPowerDelta("POWER.DEXTERITY_POWER", 1)
            );
            readers.Add(new StepReader(RoundStep.PlayerTurnEndActions, id, _ => [new GainBlock(id, 4)]));
            readers.Add(new StepReader(RoundStep.PlayerBlockClear, id, _ => [new ClearBlock(id)]));

            if (Fight == Fight.Large)
            {
                creatures.Add(
                    new CreatureState(new CreatureId(100 + player), Side.Player, 9, 9, OwnerId: id).WithPowerDelta(
                        FakeStages.GUARD,
                        1
                    )
                );
            }
        }

        if (Fight == Fight.Branching)
        {
            RandomChoice lightning = Lightning(3);
            readers.Add(
                new StepReader(
                    RoundStep.PlayerTurnEndActions,
                    new CreatureId(1),
                    _ => [lightning, lightning, lightning, lightning]
                )
            );
        }

        if (Fight == Fight.Capped)
        {
            RandomChoice light = Lightning(3);
            RandomChoice heavy = Lightning(8);
            readers.Add(
                new StepReader(
                    RoundStep.PlayerTurnEndActions,
                    new CreatureId(1),
                    _ => Enumerable.Range(1, 10).Select(hit => hit % 3 == 0 ? heavy : light)
                )
            );
        }

        if (Fight == Fight.ManySources)
        {
            readers.Add(
                new StepReader(
                    RoundStep.PlayerTurnEndActions,
                    new CreatureId(1),
                    _ => Enumerable.Range(1, 8).Select(source => Lightning(3, $"SOURCE.{source}"))
                )
            );
        }

        for (int enemy = 11; enemy <= 10 + enemies; enemy++)
        {
            CreatureId id = new(enemy);
            creatures.Add(
                new CreatureState(id, Side.Enemy, 30 + enemy, 60)
                    .WithPowerDelta("POWER.STRENGTH_POWER", 3)
                    .WithPowerDelta("POWER.VULNERABLE_POWER", 2)
                    .WithPowerDelta(FakeStages.SLIPPERY, 2)
            );
            readers.Add(Poison(id, 5));
            readers.Add(Attack(id, 7, hits));
        }

        start = new Ledger(creatures);
        runner = new ForecastRunner(new DamageResolver(new FakeStages()), readers, [SlipperyWearsOff]);
    }

    /// <summary>
    ///     Forecasts the round and summarises every creature.
    /// </summary>
    [Benchmark]
    public double Forecast()
    {
        ForecastResult result = runner.Run(start, round);
        return start.Creatures.Sum(c => result.For(c.Id).ChanceOf(0));
    }

    /// <summary>
    ///     Forecasts the round with the receipt of every creature, as the display asks for it.
    /// </summary>
    [Benchmark]
    public int Receipts()
    {
        FakeGame game = new();
        ReceiptRecorder recorder = new(start.Creatures.Select(c => c.Id).ToList(), game, game, true);
        ForecastRun run = new ForecastRunner(new DamageResolver(recorder), readers, []).Start(
            start,
            round,
            recorder: recorder
        );
        run.Advance(TimeSpan.MaxValue);
        return run.Result!.Receipts.Count;
    }
}

/// <summary>The fights the benchmarks forecast.</summary>
public enum Fight
{
    /// <summary>One player and one enemy.</summary>
    Small,

    /// <summary>
    ///     Three players with a summon each, and five enemies that each attack three times.
    /// </summary>
    Large,

    /// <summary>
    ///     One player and five enemies, with four hits on random enemies.
    /// </summary>
    Branching,

    /// <summary>
    ///     One player and five enemies, with ten hits of two sizes on random enemies, which reaches the
    ///     branch limit.
    /// </summary>
    Capped,

    /// <summary>
    ///     One player and five enemies, with eight hits on random enemies that each come from their own
    ///     source, which reaches the limit on a creature's histories.
    /// </summary>
    ManySources,
}
