using System;
using System.Collections.Generic;
using System.Linq;

using Godot;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Decides when to forecast. The game raises one event a frame at most when the combat state
///     changes, which starts a new forecast and drops the one in progress. The forecast then takes a
///     slice of each frame until it is done, and the display keeps the last finished one until then.
///     Between forecasts this listens to nothing that runs every frame.
/// </summary>
internal static class ForecastFeed
{
    private static readonly TimeSpan slice = TimeSpan.FromMilliseconds(0.25);

    private static bool listening;
    private static ForecastRun? run;

    public static void Attach()
    {
        CombatManager.Instance.StateTracker.CombatStateChanged += _ => Restart();
        CombatManager.Instance.CombatSetUp += _ => WarmUp();
        CombatManager.Instance.CombatEnded += _ => Restart();
    }

    /// <summary>
    ///     Drops any forecast in progress and starts another on the next frame.
    /// </summary>
    public static void Restart()
    {
        run = null;
        if (listening)
            return;

        listening = true;
        ((SceneTree)Engine.GetMainLoop()).ProcessFrame += OnFrame;
    }

    /// <summary>
    ///     Forecasts and draws once while each fight's room loads. The first forecast of a session waits
    ///     for its code to compile, which would show as a hitch during a turn.
    /// </summary>
    private static void WarmUp()
    {
        ForecastDisplay.Show(ForecastService.TryForecast(new WarmUpReader())?.Creatures);
        ForecastDisplay.Show(null);
    }

    private static void OnFrame()
    {
        try
        {
            run ??= ForecastDisplay.Layout is not null && PlayersCanAct() ? ForecastService.Start() : null;
            if (run is not null && !ForecastService.Advance(run, slice))
                return;

            ForecastDisplay.Show(run?.Result?.Creatures);
        }
        catch (Exception ex)
        {
            ForecastService.LogFailure(ex);
            ForecastDisplay.ShowNotPreviewed();
        }

        run = null;
        listening = false;
        ((SceneTree)Engine.GetMainLoop()).ProcessFrame -= OnFrame;
    }

    /// <summary>
    ///     Whether any player can still act this turn. After that, the round is under way, and a forecast
    ///     would count what has already happened a second time.
    /// </summary>
    private static bool PlayersCanAct()
    {
        IEnumerable<Player> players = RunManager.Instance.DebugOnlyGetState()?.Players ?? [];
        return players.Any(p => p.PlayerCombatState?.Phase is PlayerTurnPhase.Play or PlayerTurnPhase.AutoPostPlay);
    }
}
