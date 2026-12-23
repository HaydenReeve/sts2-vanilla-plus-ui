using System;
using System.Collections.Generic;
using System.Linq;

using Godot;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Decides when to forecast. The game raises one event a frame at most when the combat state
///     changes, which starts a new forecast and drops the one in progress. The forecast then takes a
///     slice of each frame until it is done, and the display keeps the last finished one until then.
///     It waits while the game runs cards and other effects, and forecasts what they left behind.
///     Between forecasts this listens to nothing that runs every frame.
/// </summary>
internal static class ForecastFeed
{
    private static readonly TimeSpan slice = TimeSpan.FromMilliseconds(0.25);

    /// <summary>
    ///     The longest each part of the warm-up may hold up the loading of a room.
    /// </summary>
    private static readonly TimeSpan warmUp = TimeSpan.FromMilliseconds(250);

    private static bool listening;
    private static ForecastRun? run;

    /// <summary>
    ///     The last finished forecast, or <see langword="null"/> once the combat has changed since.
    /// </summary>
    public static ForecastResult? Last { get; private set; }

    public static void Attach()
    {
        CombatManager.Instance.StateTracker.CombatStateChanged += OnStateChanged;
        CombatManager.Instance.CombatSetUp += OnSetUp;
        CombatManager.Instance.CombatEnded += OnEnded;
    }

    public static void Detach()
    {
        CombatManager.Instance.StateTracker.CombatStateChanged -= OnStateChanged;
        CombatManager.Instance.CombatSetUp -= OnSetUp;
        CombatManager.Instance.CombatEnded -= OnEnded;
        StopWork();
    }

    /// <summary>
    ///     Drops any forecast in progress and starts another on the next frame.
    /// </summary>
    public static void Restart()
    {
        Last = null;
        run = null;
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
        ModEntry.Failsafe.Run(WarmUp);
    }

    private static void OnEnded(CombatRoom room)
    {
        ModEntry.Failsafe.Run(Restart);
    }

    private static void Tick()
    {
        ModEntry.Failsafe.Run(OnFrame);
    }

    /// <summary>
    ///     Forecasts, draws, and writes a receipt once while each fight's room loads. The first of each in
    ///     a session waits for its code to compile, which would show as a hitch during a turn.
    /// </summary>
    private static void WarmUp()
    {
        if (ForecastDisplay.Layout is null)
            return;

        ForecastResult? forecast = ForecastService.TryForecast(warmUp, new WarmUpReader());
        ForecastDisplay.Show(forecast?.Creatures);
        ForecastDisplay.Show(null);

        if (forecast is not null
            && ForecastService.StartReceipt(forecast.Creatures.Keys.First(), new WarmUpReader()) is
                { } receipt)
            ForecastService.Advance(receipt, warmUp);
    }

    private static void OnFrame()
    {
        if (ForecastDisplay.Layout is null || !PlayersCanAct())
            run = null;
        else
        {
            if (EffectsAreRunning())
                return;

            run ??= ForecastService.Start();
            if (run is not null && !ForecastService.Advance(run, slice))
                return;
        }

        Last = run?.Result;
        ForecastDisplay.Show(Last?.Creatures);
        StopWork();
    }

    private static void StopWork()
    {
        run = null;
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
