using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Whose turn the forecast ends, and whose it starts. An extra turn belongs to some of the players
///     only: the enemies wait, and nothing of the other players' acts as it starts or ends.
/// </summary>
internal sealed class PlayerTurns
{
    /// <summary>
    ///     The powers that cost a player HP as their next turn starts, which is all that the forecast
    ///     counts of that turn.
    /// </summary>
    public static readonly IReadOnlyList<string> Costs =
    [
        PowerKeys.Of<CrimsonMantlePower>(), PowerKeys.Of<InfernoPower>(), PowerKeys.Of<PoisonPower>(),
    ];

    private readonly IReadOnlyList<Creature> ending;
    private readonly IReadOnlyList<Creature> enemies;
    private readonly IReadOnlyList<Creature> starting;

    /// <summary>
    ///     Whether any player takes another turn straight away.
    /// </summary>
    public bool Again { get; }

    /// <summary>
    ///     The steps of the round, then those of the players' next turn in which <see cref="Costs"/> act.
    ///     The one before them starts each count of the HP lost in a turn again.
    /// </summary>
    public IEnumerable<RoundStep> Steps => Enum
        .GetValues<RoundStep>()
        .Where(s => s < (Again ? RoundStep.EnemyTurnStartBefore : RoundStep.PlayerTurnStartBefore)
            || s is RoundStep.PlayerTurnStartBefore or RoundStep.PlayerSetUp or RoundStep.PlayerTurnStart
        );

    /// <summary>
    ///     Reads the turns of <paramref name="combat"/>, as if <paramref name="played"/> had been played.
    /// </summary>
    public PlayerTurns(ICombatState combat, CardModel? played)
    {
        IReadOnlyList<Player> now = CombatManager.Instance.PlayersTakingExtraTurn;
        // Pael's Eye is apart from these, because playing a card stops it.
        IReadOnlyList<Player> again = KnownAnswers.Keep(combat, nameof(PlayerTurns), TakeAnother);
        List<Creature> next = combat
            .Players.Where(p => TurnReaders.LosesHand(p, played) || again.Contains(p))
            .Select(p => p.Creature)
            .ToList();
        Again = next.Count > 0;
        enemies = combat.GetCreaturesOnSide(CombatSide.Enemy);
        ending = (now.Count > 0 ? now : combat.Players).Select(p => p.Creature).ToList();
        starting = Again ? next : combat.Players.Select(p => p.Creature).ToList();

        IReadOnlyList<Player> TakeAnother()
        {
            List<AbstractModel> listeners = combat
                .IterateHookListeners()
                .Where(l => LedgerListeners.IsFromGame(l) && l is not PaelsEye)
                .ToList();
            return combat
                .Players.Where(p => listeners.Any(l => l.ShouldTakeExtraTurnEarly(p) || l.ShouldTakeExtraTurn(p)))
                .ToList();
        }
    }

    /// <summary>
    ///     Returns the creatures whose turn starts or ends at <paramref name="step"/>.
    /// </summary>
    public IReadOnlyList<Creature> At(RoundStep step)
    {
        return step.IsTurnOf(Side.Enemy) ? enemies : step < RoundStep.EnemyTurnStartBefore ? ending : starting;
    }

    /// <summary>
    ///     Returns the number of the round that <paramref name="step"/> of <paramref name="combat"/> comes
    ///     in.
    /// </summary>
    public int RoundAt(RoundStep step, ICombatState combat)
    {
        return combat.RoundNumber + (step >= RoundStep.PlayerTurnStartBefore && !Again ? 1 : 0);
    }

    /// <summary>
    ///     Returns the number of the turn that the player with <paramref name="state"/> is in at
    ///     <paramref name="step"/>.
    /// </summary>
    public int TurnAt(RoundStep step, PlayerCombatState state)
    {
        bool isNext = step >= RoundStep.PlayerTurnStartBefore
            && starting.Any(c => c.Player?.PlayerCombatState == state);
        return state.TurnNumber + (isNext ? 1 : 0);
    }

    /// <summary>
    ///     Whether <paramref name="creature"/> does anything at <paramref name="step"/>. An enemy can
    ///     always act in the players' turn, and a pet can in its owner's.
    /// </summary>
    public bool TakesPart(RoundStep step, Creature creature)
    {
        return step == RoundStep.CardPlay
            || creature.Side == CombatSide.Enemy
            || step.IsTurnOf(Side.Enemy)
            || At(step).Contains(creature.PetOwner?.Creature ?? creature);
    }
}
