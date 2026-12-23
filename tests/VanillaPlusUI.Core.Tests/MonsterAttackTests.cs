using System.Collections.Generic;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

using Xunit;

using static VanillaPlusUI.Core.Tests.FakeRound;

namespace VanillaPlusUI.Core.Tests;

public class MonsterAttackTests
{
    private static readonly CreatureId you = new(1);
    private static readonly CreatureId enemy = new(10);

    /// <summary>
    ///     Another mod halves each hit and doubles the count, and shows it. The planned 12 becomes 6
    ///     twice. The Buffer stack takes the first 6, so the player loses 6. The planned hit would cost 0.
    /// </summary>
    [Fact]
    public void AnAttackSplitInTwoSpendsTheBufferOnItsFirstHalf()
    {
        Assert.Equal(66 - 6, HpAfter([new MonsterAttack(6, 2)], [new MonsterAttack(12, 1)], 1));
    }

    /// <summary>
    ///     Halves round up, so a planned 9 becomes 5 twice, and costs 10 instead of 9.
    /// </summary>
    [Fact]
    public void AnOddAttackSplitInTwoCostsOneMore()
    {
        Assert.Equal(66 - 10, HpAfter([new MonsterAttack(5, 2)], [new MonsterAttack(9, 1)]));
    }

    /// <summary>
    ///     A monster shown to attack, buff itself, and attack again hits for 7 and then for 7.
    /// </summary>
    [Fact]
    public void AMoveShownTwiceHitsTwice()
    {
        MonsterAttack attack = new(7, 1);

        Assert.Equal(66 - 14, HpAfter([attack, null, attack], [attack, null]));
    }

    /// <summary>
    ///     A shown stun or sleep is no attack, whatever the planned move says.
    /// </summary>
    [Fact]
    public void AMonsterShownNotToAttackDealsNothing()
    {
        Assert.Equal(66, HpAfter([null], [new MonsterAttack(12, 1)]));
    }

    [Fact]
    public void ThePlannedMoveCountsWhileNothingIsShown()
    {
        Assert.Equal(66 - 12, HpAfter([], [new MonsterAttack(12, 1)]));
    }

    private static int HpAfter(
        IReadOnlyList<MonsterAttack?> shown,
        IReadOnlyList<MonsterAttack?> planned,
        int buffer = 0
    )
    {
        Ledger start = new(
            [
                new CreatureState(you, Side.Player, 66, 80).WithPowerDelta(FakeStages.BUFFER, buffer),
                new CreatureState(enemy, Side.Enemy, 40, 46),
            ]
        );
        StepReader move = new(
            RoundStep.EnemyActions,
            enemy,
            _ => MonsterAttack.Hits(enemy, shown, planned, c => c.Side == Side.Player)
        );
        LambdaReactor bufferSpends = new((change, _) =>
            change is HpLossModified modified ? [new ChangePower(modified.Creature, FakeStages.BUFFER, -1)] : []
        );

        return Run(start, [move], [bufferSpends]).For(you).Likeliest.Hp;
    }
}
