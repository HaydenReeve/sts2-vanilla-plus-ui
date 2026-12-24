using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using Godot;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Decides when to forecast. The game raises one event a frame at most when the combat state
///     changes, which starts a new forecast and drops the one in progress. A hovered card starts one
///     more, of the round after that card. The forecast then takes a slice of each frame until it is
///     done, and the display keeps the last finished one until then. It waits while the game runs
///     cards and other effects, and forecasts what they left behind. It also waits while the code of
///     something new in the fight is read in the background, and never holds a frame for it. Between
///     forecasts this listens to nothing that runs every frame.
/// </summary>
internal static class ForecastFeed
{
    private static readonly TimeSpan slice = TimeSpan.FromMilliseconds(0.25);

    /// <summary>
    ///     The longest that a rehearsal may hold up the fade into a room.
    /// </summary>
    private static readonly TimeSpan longestRehearsal = TimeSpan.FromMilliseconds(250);

    /// <summary>
    ///     The forecast in progress of the round after the hovered card.
    /// </summary>
    private static ForecastRun? afterCard;

    private static bool listening;
    private static (CardModel Card, Creature? Target)? preview;
    private static bool rehearsal;

    /// <summary>
    ///     The forecast of the round as it stands, which no card has a part in. It stays here once it is
    ///     done, until the combat changes.
    /// </summary>
    private static ForecastRun? round;

    /// <summary>
    ///     The last finished forecast of the round as it stands, without a card, or <see langword="null"/>
    ///     once the combat has changed since.
    /// </summary>
    public static ForecastResult? Last => round?.Result;

    /// <summary>
    ///     The card whose preview was last asked for, or <see langword="null"/> when none is.
    /// </summary>
    public static CardModel? Previewed => preview?.Card;

    /// <summary>
    ///     Starts to listen for changes to the fight.
    /// </summary>
    public static void Attach()
    {
        CombatManager.Instance.StateTracker.CombatStateChanged += OnStateChanged;
        CombatManager.Instance.CombatSetUp += OnSetUp;
        CombatManager.Instance.CombatEnded += OnEnded;
    }

    /// <summary>
    ///     Stops listening and drops every forecast.
    /// </summary>
    public static void Detach()
    {
        CombatManager.Instance.StateTracker.CombatStateChanged -= OnStateChanged;
        CombatManager.Instance.CombatSetUp -= OnSetUp;
        CombatManager.Instance.CombatEnded -= OnEnded;
        round = null;
        StopWork();
    }

    /// <summary>
    ///     Shows the round as if <paramref name="card"/> had been played on <paramref name="target"/>,
    ///     until <see cref="EndPreview"/> or until the card leaves the hand. A new card or target drops
    ///     the preview in progress.
    /// </summary>
    public static void Preview(CardModel card, Creature? target)
    {
        if (preview == (card, target))
            return;

        preview = (card, target);
        Work();
    }

    /// <summary>Goes back to the round without a card.</summary>
    public static void EndPreview()
    {
        if (preview is null)
            return;

        preview = null;
        Work();
    }

    /// <summary>
    ///     Drops every forecast and starts another on the next frame.
    /// </summary>
    public static void Restart()
    {
        round = null;
        Work();
    }

    private static void Work()
    {
        afterCard = null;
        if (listening)
            return;

        listening = true;
        ((SceneTree)Engine.GetMainLoop()).ProcessFrame += Tick;
    }

    // The game raises these inside its own set-up and turn loop, so nothing may escape them.
    private static void OnStateChanged(CombatState combat)
    {
        ModEntry.Failsafe.Run(Restart);
    }

    private static void OnSetUp(CombatState combat)
    {
        ModEntry.Failsafe.Run(() =>
            {
                OtherMods.Refresh(combat);
                rehearsal = true;
                Restart();
            }
        );
    }

    private static void OnEnded(CombatRoom room)
    {
        preview = null;
        ModEntry.Failsafe.Run(Restart);
    }

    private static void Tick()
    {
        ModEntry.Failsafe.Run(OnFrame);
    }

    /// <summary>
    ///     Forecasts and draws once before each fight's first turn, behind the fade into its room. The
    ///     first of each in a session waits for its code to compile, which would show as a hitch during a
    ///     turn.
    /// </summary>
    private static void Rehearse()
    {
        rehearsal = false;
        if (ForecastService.Rehearse(longestRehearsal) is not
            { } forecast)
            return;

        ForecastDisplay.Show(forecast);
        ForecastDisplay.Show(null);
    }

    private static void OnFrame()
    {
        long began = Stopwatch.GetTimestamp();

        // Once a player can act, a rehearsal would be the hitch it is there to prevent.
        rehearsal &= ForecastDisplay.IsOn && !PlayersCanAct();

        if (rehearsal)
        {
            if (ModelReader.KnowsFight())
                Rehearse();

            return;
        }

        if (!ForecastDisplay.IsOn || !PlayersCanAct())
        {
            round = null;
            Finish(null);
            return;
        }

        ForecastRun? run = round?.IsDone == true ? afterCard : round;
        if (EffectsAreRunning() || (run is null && !ModelReader.KnowsFight()))
            return;

        if (round?.IsDone != true)
        {
            round ??= ForecastService.Start();
            if (round is not null && !ForecastService.Advance(round, Left()))
                return;

            // A preview takes its first slice on the next frame, and the display waits for it.
            if (Last is not null && preview is not null)
                return;
        }

        if (preview is
            {
                // Once the card is played, the fight already holds what it did.
                Card.Pile.Type: PileType.Hand,
            } hovered)
        {
            afterCard ??= ForecastService.StartPreview(hovered.Card, hovered.Target);
            if (afterCard is not null && !ForecastService.Advance(afterCard, Left()))
                return;

            Finish(hovered.Card.Id.ToString());
            return;
        }

        Finish(null);
        return;

        // A start can use up the slice by itself, and the run then only takes its smallest step.
        TimeSpan Left()
        {
            return slice - Stopwatch.GetElapsedTime(began);
        }
    }

    /// <summary>
    ///     Shows the round after the card that <paramref name="cardId"/> names, or the round as it stands
    ///     when there is no card or it was refused, which is the closest thing that is still right.
    /// </summary>
    private static void Finish(string? cardId)
    {
        if (afterCard?.Result is
            { } result)
            ForecastDisplay.Show(result, Last, cardId);
        else
            ForecastDisplay.Show(Last, refused: afterCard?.Refused);

        StopWork();
    }

    private static void StopWork()
    {
        afterCard = null;
        if (!listening)
            return;

        listening = false;
        ((SceneTree)Engine.GetMainLoop()).ProcessFrame -= Tick;
    }

    /// <summary>
    ///     Whether any player can still act this turn. After that, the round is under way, and a forecast
    ///     would count what has already happened a second time.
    /// </summary>
    private static bool PlayersCanAct()
    {
        return AnyPlayerIn(PlayerTurnPhase.Play) || AnyPlayerIn(PlayerTurnPhase.AutoPostPlay);
    }

    /// <summary>
    ///     Whether the game is partway through a card, or through what happens as the players' turn starts
    ///     or ends. Some effects keep notes for the hit in progress, and a forecast between two of its
    ///     steps would spoil them.
    /// </summary>
    private static bool EffectsAreRunning()
    {
        RunManager game = RunManager.Instance;
        return game.ActionQueueSynchronizer.CombatState != ActionSynchronizerCombatState.PlayPhase
            || game.ActionExecutor.CurrentlyRunningAction?.State == GameActionState.Executing
            || AnyPlayerIn(PlayerTurnPhase.AutoPostPlay);
    }

    private static bool AnyPlayerIn(PlayerTurnPhase phase)
    {
        IEnumerable<Player> players = RunManager.Instance.DebugOnlyGetState()?.Players ?? [];
        return players.Any(p => p.PlayerCombatState?.Phase == phase);
    }
}
