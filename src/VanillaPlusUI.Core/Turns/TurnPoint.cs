using System;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Core.Turns;

/// <summary>
///     When a creature's effect acts in its own side's turn, in the order the game runs them within a
///     turn's start or its end.
/// </summary>
public enum TurnPoint
{
    /// <summary>After the side's block has cleared.</summary>
    BlockCleared,

    /// <summary>
    ///     As a player's energy comes back, before anything else of <see cref="SetUp"/>.
    /// </summary>
    EnergyReset,

    /// <summary>
    ///     As a player draws their hand. Enemies have no such point.
    /// </summary>
    SetUp,

    /// <summary>The after-turn-start hook.</summary>
    Start,

    /// <summary>The turn-end hook, very early pass.</summary>
    EndVeryEarly,

    /// <summary>The turn-end hook, early pass.</summary>
    EndEarly,

    /// <summary>The turn-end hook, normal pass.</summary>
    End,

    /// <summary>The after-turn-end hook.</summary>
    AfterEnd,

    /// <summary>The after-turn-end hook, late pass.</summary>
    AfterEndLate,

    /// <summary>
    ///     The after-turn-end hook of the enemies' turn, whichever side the creature is on.
    /// </summary>
    AfterEnemiesEnd,
}

/// <summary>
///     Places a <see cref="TurnPoint"/> in the round.
/// </summary>
public static class TurnPoints
{
    /// <summary>
    ///     Returns the step at which <paramref name="point"/> comes for a creature on
    ///     <paramref name="side"/>, or <see langword="null"/> when that side has no such point.
    /// </summary>
    public static RoundStep? StepFor(this TurnPoint point, Side side)
    {
        bool enemy = side == Side.Enemy;
        return point switch
        {
            TurnPoint.BlockCleared => enemy ? RoundStep.EnemyBlockClear : RoundStep.PlayerBlockCleared,
            TurnPoint.EnergyReset or TurnPoint.SetUp => enemy ? null : RoundStep.PlayerSetUp,
            TurnPoint.Start => enemy ? RoundStep.EnemyTurnStart : RoundStep.PlayerTurnStart,
            TurnPoint.EndVeryEarly => enemy ? RoundStep.EnemyTurnEndVeryEarly : RoundStep.PlayerTurnEndVeryEarly,
            TurnPoint.EndEarly => enemy ? RoundStep.EnemyTurnEndEarly : RoundStep.PlayerTurnEndEarly,
            TurnPoint.End => enemy ? RoundStep.EnemyTurnEnd : RoundStep.PlayerTurnEnd,
            TurnPoint.AfterEnd => enemy ? RoundStep.EnemyAfterTurnEnd : RoundStep.PlayerAfterTurnEnd,
            TurnPoint.AfterEndLate => enemy ? RoundStep.EnemyAfterTurnEnd : RoundStep.PlayerAfterTurnEndLate,
            TurnPoint.AfterEnemiesEnd => RoundStep.EnemyAfterTurnEnd,
            _ => throw new ArgumentOutOfRangeException(nameof(point), point, "The round has no place for this point."),
        };
    }

    /// <summary>
    ///     Returns which pass of its step <paramref name="point"/> comes in for a creature on
    ///     <paramref name="side"/>. The game goes through everything in the fight once for each hook, and
    ///     a step can hold several. Most effects come in pass 0.
    /// </summary>
    public static int Pass(this TurnPoint point, Side side)
    {
        return point switch
        {
            // Only other mods act in the four hooks that come between.
            TurnPoint.EnergyReset => -5,
            TurnPoint.AfterEndLate when side == Side.Enemy => 1,
            _ => 0,
        };
    }

    /// <summary>
    ///     Whether the game goes through everything in the fight once for the whole side at
    ///     <paramref name="point"/>. At the others it does so anew for each creature, by when a power that
    ///     is gone no longer acts.
    /// </summary>
    public static bool IsSideWide(this TurnPoint point)
    {
        return point >= TurnPoint.Start;
    }

    /// <summary>
    ///     Whether <paramref name="step"/> falls in the turn of <paramref name="side"/>.
    /// </summary>
    public static bool IsTurnOf(this RoundStep step, Side side)
    {
        bool enemies = step is >= RoundStep.EnemyTurnStartBefore and < RoundStep.PlayerTurnStartBefore;
        return enemies == (side == Side.Enemy);
    }
}
