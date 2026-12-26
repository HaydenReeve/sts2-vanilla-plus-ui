using System;
using System.Collections.Generic;

using Shouldly;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Lethal;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     How much damage a creature is from its Doom, by the game's order: an enemy's comes due as its
///     turn ends, and a player's after theirs.
/// </summary>
public class DoomAheadTests
{
    private const string DOOM = "Doom";
    private const string ORB = "Orb";

    private static readonly CreatureId you = new(1);
    private static readonly CreatureId enemyA = new(10);
    private static readonly CreatureId enemyB = new(11);

    private static readonly FakeGame game = new();

    [Fact]
    public void AnEnemyIsAsFarFromDoomAsItsHpWhenDoomComesDue()
    {
        // 267 goes to 249 before Doom 234 comes due, and to 206 after it.
        Ledger start = Fight(Enemy(267, 234));

        Ahead(enemyA, start, Loses(RoundStep.PlayerTurnEnd, 18), Loses(RoundStep.PlayerTurnStart, 43))
            .ShouldBe(new DoomAhead(15, false, true, false));
        Ahead(enemyA, start, Loses(RoundStep.PlayerTurnEnd, 18)).ShouldBe(new DoomAhead(15, false, false, true));
    }

    [Fact]
    public void WhatIsLeftOutPutsItInDoubt()
    {
        StepReader unread = new(RoundStep.PlayerTurnEnd, you, _ => [new LeaveOut(enemyA, ORB)]);

        Ahead(enemyA, Fight(Enemy(267, 234)), unread, Loses(RoundStep.PlayerTurnStart, 61))
            .ShouldBe(new DoomAhead(33, true, true, true));
    }

    [Fact]
    public void DamageNowMustGetPastTheBlockToo()
    {
        StepReader clear = new(RoundStep.EnemyBlockClear, enemyA, _ => [new ClearBlock(enemyA)]);

        Ahead(enemyA, Fight(Enemy(40, 30) with { Block = 6 }), clear).Damage.ShouldBe(16);
    }

    [Fact]
    public void ARandomHitLeavesTheWorstForThePlayer()
    {
        Ledger start = Fight(Enemy(40, 30), new CreatureState(enemyB, Side.Enemy, 40, 40));
        StepReader orb = new(RoundStep.PlayerTurnEnd, you, _ => [Lightning(3)]);

        Ahead(enemyA, start, orb).ShouldBe(new DoomAhead(10, true, false, true));
    }

    [Fact]
    public void DoomThatKillsIsNotAhead()
    {
        Ahead(enemyA, Fight(Enemy(30, 30))).ShouldBe(new DoomAhead(null, false, false, true));
    }

    [Fact]
    public void APlayersDoomComesDueBeforeTheEnemiesAct()
    {
        Ledger start = new([
            new CreatureState(you, Side.Player, 50, 80).WithPowerDelta(DOOM, 38), new(enemyA, Side.Enemy, 40, 40),
        ]);
        StepReader attack = new(
            RoundStep.EnemyActions,
            enemyA,
            _ => [new Hit(new DamageRequest(you, 14, enemyA, DamageFlags.Move, HpLoss.ATTACK))]
        );

        Ahead(you, start, attack).ShouldBe(new DoomAhead(12, false, true, false));
    }

    private static Ledger Fight(params CreatureState[] enemies)
    {
        return new Ledger([new CreatureState(you, Side.Player, 80, 80), .. enemies]);
    }

    private static CreatureState Enemy(int hp, int doom)
    {
        return new CreatureState(enemyA, Side.Enemy, hp, 300).WithPowerDelta(DOOM, doom);
    }

    private static StepReader Loses(RoundStep step, int amount)
    {
        return new StepReader(
            step,
            you,
            _ => [new Hit(new DamageRequest(enemyA, amount, null, DamageFlags.Unblockable, ORB))]
        );
    }

    private static DoomAhead Ahead(CreatureId creature, Ledger start, params IEffectReader[] readers)
    {
        TurnReader doom = new(
            new PowerRules(new TurnEffects(new PlainStages())).Doom(DOOM, _ => []),
            [],
            new Dictionary<CreatureId, IReadOnlyList<string>>()
        );
        ReceiptRecorder recorder = new([creature], game, game);
        ForecastRun run = new ForecastRunner(new DamageResolver(recorder), [.. readers, doom], []).Start(
            start,
            Steps,
            recorder: recorder
        );
        run.Advance(TimeSpan.MaxValue);
        return DoomAhead.Of(run.Result!, creature, DOOM);
    }
}
