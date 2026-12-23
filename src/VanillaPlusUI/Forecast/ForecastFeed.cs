using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using Godot;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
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
        TaskHelper.RunSafely(Task.Run(CompileAhead));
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
    ///     Compiles the mod's code away from the main thread.
    /// </summary>
    private static void CompileAhead()
    {
        const BindingFlags all = BindingFlags.DeclaredOnly
            | BindingFlags.Instance
            | BindingFlags.Static
            | BindingFlags.Public
            | BindingFlags.NonPublic;
        IEnumerable<MethodBase> methods = new[] { typeof(ForecastFeed).Assembly, typeof(ForecastRun).Assembly }
            .SelectMany(a => a.GetTypes())
            .Where(t => !t.ContainsGenericParameters)
            .SelectMany(t => t.GetMethods(all).Concat<MethodBase>(t.GetConstructors(all)))
            .Where(m => m is
                {
                    IsAbstract: false, ContainsGenericParameters: false,
                }
            );
        foreach (MethodBase method in methods)
            RuntimeHelpers.PrepareMethod(method.MethodHandle);
    }

    /// <summary>
    ///     Forecasts and draws once while the room loads. The first forecast of a session waits for its
    ///     code to compile, which would show as a hitch during a turn.
    /// </summary>
    private static void WarmUp()
    {
        if (ForecastDisplay.Layout is null)
            return;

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
        if (!CombatManager.Instance.IsInProgress
            || RunManager.Instance.DebugOnlyGetState() is not
                { } state)
            return false;

        foreach (Player player in state.Players)
        {
            if (player.PlayerCombatState?.Phase is PlayerTurnPhase.Play or PlayerTurnPhase.AutoPostPlay)
                return true;
        }

        return false;
    }
}
