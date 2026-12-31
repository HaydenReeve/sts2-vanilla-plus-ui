using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Display;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Keeps the last forecast on show from the end of the players' turn until they can act again.
///     It takes each part of it away as the game does what it says. It doesn't start a forecast of
///     its own, and does nothing in a frame where nothing in the fight changes.
/// </summary>
[HarmonyPatch]
internal static class RoundFollower
{
    private static ICombatState? combat;
    private static IReadOnlyList<Creature> creatures = [];
    private static bool isShown;

    /// <summary>
    ///     The part of the round that the game has come to. Everything before it is over.
    /// </summary>
    private static ReceiptMoment moment;

    /// <summary>
    ///     The round that the game plays, or <see langword="null"/> when no finished forecast fits it.
    /// </summary>
    private static RoundInPlay? round;

    /// <summary>
    ///     Whether the players' turn has ended, and their next one hasn't come.
    /// </summary>
    public static bool IsFollowing { get; private set; }

    /// <summary>What the forecast says is still to come.</summary>
    public static ForecastResult? Left => round?.Left;

    /// <summary>
    ///     Plays the first thing that <paramref name="forecast"/> says of each creature, for
    ///     <see cref="ForecastFeed"/> to do before a fight.
    /// </summary>
    public static void Rehearse(ForecastResult forecast)
    {
        RoundInPlay played = new(forecast);

        foreach ((CreatureId id, Receipt receipt) in forecast.Receipts)
        {
            if (receipt.Lines is [{ } first, ..])
            {
                played.Follow(
                    id,
                    receipt.Hp + (first.HpChange / first.Times),
                    receipt.Block + (first.BlockChange / first.Times)
                );
            }

            played.FinishMove(id);
        }

        played.Reach(ReceiptMoment.PlayerTurnStart);
    }

    /// <summary>
    ///     Lets go of the round, and leaves the display as it is.
    /// </summary>
    public static void Stop()
    {
        IsFollowing = false;
        round = null;
        combat = null;
        CombatManager.Instance.History.Changed -= OnHistoryChanged;

        foreach (Creature creature in creatures)
        {
            creature.BlockChanged -= OnValueChanged;
            creature.CurrentHpChanged -= OnValueChanged;
        }

        creatures = [];
    }

    /// <summary>
    ///     Shows what is still to come if that has changed since the last time. The game sets out its own
    ///     bars in the same frame.
    /// </summary>
    public static void ShowChange()
    {
        ReceiptMoment now = MomentNow();

        if (now != moment)
        {
            moment = now;
            isShown &= round?.Reach(now) != true;
        }

        if (!isShown)
            Show();
    }

    /// <summary>Shows what is still to come.</summary>
    public static void Show()
    {
        isShown = true;
        if (ForecastDisplay.IsOn)
            ForecastDisplay.Show(Left);
    }

    /// <summary>
    ///     Starts once every player has ended their turn and nothing of its end has run, and stops as the
    ///     players can act again, or as the fight ends. Harmony calls this by reflection.
    /// </summary>
    [HarmonyPrefix]
    [HarmonyPatch(typeof(ActionQueueSynchronizer), nameof(ActionQueueSynchronizer.SetCombatState))]
    // ReSharper disable once UnusedMember.Local
    private static void BeforeSetCombatState(ActionSynchronizerCombatState combatState)
    {
        if (combatState == ActionSynchronizerCombatState.EndTurnPhaseOne && !IsFollowing)
            ModEntry.Failsafe.Run(Start);
        else if (combatState == ActionSynchronizerCombatState.PlayPhase && IsFollowing)
            ModEntry.Failsafe.Run(Finish);
        else if (combatState == ActionSynchronizerCombatState.NotInCombat)
            ModEntry.Failsafe.Run(Stop);
    }

    // The game raises these in the middle of its turn, so nothing may escape them.
    private static void OnValueChanged(int before, int after)
    {
        ModEntry.Failsafe.Run(FollowCreatures);
    }

    private static void OnHistoryChanged()
    {
        ModEntry.Failsafe.Run(FollowMove);
    }

    private static void Start()
    {
        IsFollowing = true;
        moment = ReceiptMoment.PlayerTurnEnd;
        isShown = false;
        combat = RunManager.Instance.DebugOnlyGetState()?.Players.FirstOrDefault()?.Creature.CombatState;
        if (combat is null)
            return;

        ForecastResult? forecast = ForecastFeed.EndTurn(out string? missing);
        ForecastLog.EndTurn(combat, forecast, missing);
        if (forecast is null)
            return;

        round = new RoundInPlay(forecast);
        creatures = combat.Creatures.ToList();
        CombatManager.Instance.History.Changed += OnHistoryChanged;

        foreach (Creature creature in creatures)
        {
            creature.BlockChanged += OnValueChanged;
            creature.CurrentHpChanged += OnValueChanged;
        }

        FollowCreatures();
    }

    /// <summary>
    ///     Lets go of a round that has been played. What is left of it never came, such as a hit that one
    ///     of several creatures would take.
    /// </summary>
    private static void Finish()
    {
        Stop();
        if (ForecastDisplay.IsOn)
            ForecastDisplay.Show(null);
    }

    private static void FollowCreatures()
    {
        foreach (Creature creature in creatures)
        {
            if (round?.Follow(
                    CreatureMap.IdOf(creature),
                    creature.CurrentHp,
                    creature.Block,
                    creature.Monster?.IsPerformingMove == true
                )
                == true)
                isShown = false;
        }
    }

    private static void FollowMove()
    {
        if (CombatManager.Instance.History.Entries.LastOrDefault() is MonsterPerformedMoveEntry move
            && round?.FinishMove(CreatureMap.IdOf(move.Monster.Creature)) == true)
            isShown = false;
    }

    private static ReceiptMoment MomentNow()
    {
        if (combat?.CurrentSide == CombatSide.Enemy)
        {
            return CombatManager.Instance.IsEnemyTurnStarted
                ? ReceiptMoment.EnemyActions
                : ReceiptMoment.EnemyTurnStart;
        }

        return moment == ReceiptMoment.PlayerTurnEnd ? moment : ReceiptMoment.PlayerTurnStart;
    }
}
