using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Tests;

public class TurnLossCounterTests
{
    private static readonly CreatureId you = new(1);
    private static readonly CreatureId enemy = new(10);

    /// <summary>
    ///     Beating Remnant lets its owner lose at most 20 HP a turn. The first 15 leaves room for 5 of the
    ///     second, so 25 HP becomes 5. Capping each hit alone would take 30 and forecast a death.
    /// </summary>
    [Fact]
    public void TwoHitsShareOneCap()
    {
        CreatureForecast forecast = Player(25, 0, 2);

        Assert.Equal(25 - 15 - 5, forecast.Likeliest.Hp);
        Assert.Null(forecast.Death);
    }

    /// <summary>
    ///     HP the player already lost this turn counts too. After 12, a hit of 15 costs 20 - 12 = 8.
    /// </summary>
    [Fact]
    public void HpLostBeforeTheForecastCounts()
    {
        Assert.Equal(60 - 8, Player(60, 12, 1).Likeliest.Hp);
    }

    /// <summary>
    ///     HP regained gives the cap no more room. The first 15 leaves 5 of the 20, and 10 HP come back
    ///     before the second, so 60 HP ends on 60 - 15 + 10 - 5.
    /// </summary>
    [Fact]
    public void HealingBetweenTwoHitsLeavesTheCountAlone()
    {
        Ledger start = new([Capped(you, Side.Player, 60, 20, 0), new CreatureState(enemy, Side.Enemy, 40, 40)]);
        TurnLossCounter counter = Counter(RoundStep.PlayerTurnStartBefore);
        StepReader heal = new(RoundStep.EnemyActions, enemy, _ => [new Heal(you, 10)]);

        ForecastResult result = Run(start, [counter, Attack(enemy, 15), heal, Attack(enemy, 15)], [counter]);

        Assert.Equal(((60 - 15) + 10) - 5, result.For(you).Likeliest.Hp);
    }

    /// <summary>
    ///     Hardened Shell of 15 has taken all 15 this turn, and starts again as the enemies' turn does.
    ///     Two Poison ticks of 9 then cost 9 and 15 - 9 = 6.
    /// </summary>
    [Fact]
    public void TheCountStartsAgainWithTheTurn()
    {
        Ledger start = new([Capped(enemy, Side.Enemy, 40, 15, 15)]);
        TurnLossCounter counter = Counter(RoundStep.EnemyTurnStartBefore);

        ForecastResult result = Run(start, [counter, Poison(enemy, 9), Poison(enemy, 9)], [counter]);

        Assert.Equal(40 - 9 - 6, result.For(enemy).Likeliest.Hp);
    }

    private static CreatureForecast Player(int hp, int lost, int hits)
    {
        Ledger start = new([Capped(you, Side.Player, hp, 20, lost), new CreatureState(enemy, Side.Enemy, 40, 40)]);
        TurnLossCounter counter = Counter(RoundStep.PlayerTurnStartBefore);

        return Run(start, [counter, Attack(enemy, 15, hits)], [counter]).For(you);
    }

    private static CreatureState Capped(CreatureId id, Side side, int hp, int cap, int lost)
    {
        return new CreatureState(id, side, hp, 80)
            .WithPowerDelta(FakeStages.CAP, cap)
            .WithPowerDelta(FakeStages.LOST_THIS_TURN, lost);
    }

    private static TurnLossCounter Counter(params RoundStep[] resets)
    {
        return new TurnLossCounter(FakeStages.LOST_THIS_TURN, c => c.PowerAmount(FakeStages.CAP) > 0, resets);
    }
}
