namespace VanillaPlusUI.Core.Rounds;

/// <summary>
///     The points in one round, from a card the players may still play to the start of their next
///     turn, in the order the game runs them. At each step the runner visits every creature in combat
///     order, allies first, and asks each reader what that creature does.
/// </summary>
public enum RoundStep
{
    /// <summary>
    ///     A player plays the card being previewed. Nothing happens here in a forecast without one.
    /// </summary>
    CardPlay,

    /// <summary>
    ///     The players' turn-end hook, very early pass.
    /// </summary>
    PlayerTurnEndVeryEarly,

    /// <summary>
    ///     The players' turn-end hook, early pass, such as Plating.
    /// </summary>
    PlayerTurnEndEarly,

    /// <summary>The players' turn-end hook, normal pass.</summary>
    PlayerTurnEnd,

    /// <summary>
    ///     Each player in turn ends their turn: their orbs trigger, such as Frost and Lightning passives,
    ///     then cards left in their hand trigger their turn-end effect, such as Burn and Regret.
    /// </summary>
    PlayerTurnEndActions,

    /// <summary>
    ///     The players' after-turn-end hook, where player Doom kills and debuffs tick down.
    /// </summary>
    PlayerAfterTurnEnd,

    /// <summary>
    ///     The players' after-turn-end hook, late pass, such as Disintegration.
    /// </summary>
    PlayerAfterTurnEndLate,

    /// <summary>The enemies' turn-start hook.</summary>
    EnemyTurnStartBefore,

    /// <summary>
    ///     The enemies' block clears, unless something retains it.
    /// </summary>
    EnemyBlockClear,

    /// <summary>
    ///     The enemies' after-turn-start hook, where Poison ticks.
    /// </summary>
    EnemyTurnStart,

    /// <summary>
    ///     Each enemy takes its move, in combat order.
    /// </summary>
    EnemyActions,

    /// <summary>
    ///     The enemies' turn-end hook, very early pass.
    /// </summary>
    EnemyTurnEndVeryEarly,

    /// <summary>
    ///     The enemies' turn-end hook, early pass, such as Plating.
    /// </summary>
    EnemyTurnEndEarly,

    /// <summary>
    ///     The enemies' turn-end hook, normal pass, where enemy Doom kills.
    /// </summary>
    EnemyTurnEnd,

    /// <summary>
    ///     The enemies' after-turn-end hook, where their debuffs tick down.
    /// </summary>
    EnemyAfterTurnEnd,

    /// <summary>The players' turn-start hook.</summary>
    PlayerTurnStartBefore,

    /// <summary>
    ///     The players' block clears, unless something retains it.
    /// </summary>
    PlayerBlockClear,

    /// <summary>
    ///     The players' after-block-cleared hook, once every player's block has. What an enemy gains then
    ///     reaches no other enemy, so that comes with <see cref="EnemyBlockClear"/>.
    /// </summary>
    PlayerBlockCleared,

    /// <summary>
    ///     Each player's own turn-start hook, as they draw their hand, such as Inferno.
    /// </summary>
    PlayerSetUp,

    /// <summary>
    ///     The players' after-turn-start hook, after the draw, where player Poison ticks.
    /// </summary>
    PlayerTurnStart,
}
