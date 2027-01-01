using System;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core;
using VanillaPlusUI.Core.Reports;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI;

/// <summary>
///     Entry point the game calls when it loads the mod. It also holds the two ways out of the mod
///     during play: the failsafe, and a switch that turns the forecast off and on. The player has a
///     key and a tickbox in the settings for it. The switch also brings the mod back after the
///     failsafe has turned it off.
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    /// <summary>
    ///     The game reads F9 only in its trailer mode. F8 is free in the game, but other mods use it.
    /// </summary>
    private const Key SWITCH = Key.F9;

    private static readonly SavedSwitch saved = new("switch.txt");

    /// <summary>
    ///     Whether the mod reports what goes wrong in it. Only tests replace it.
    /// </summary>
    internal static ReportSwitch Reports { get; set; } = new(ReportSwitch.SERVICE)
    {
#if DEBUG || UAT
        AlwaysLogs = true,
#endif
    };

    /// <summary>
    ///     Everything of the mod's that the game calls runs through this.
    /// </summary>
    internal static Failsafe Failsafe { get; } = new(
        PutBack,
        action => Callable.From(action).CallDeferred(),
        message => Log.Warn($"[VanillaPlusUI] {message}"),
        (error, effect, during) => Reports.Tell(error, effect, during)
    );

    /// <summary>
    ///     Runs once during Slay the Spire 2 mod initialization.
    /// </summary>
    public static void Initialize()
    {
        Harmony harmony = new("VanillaPlusUI");

        try
        {
#if DEBUG || UAT
            // It goes first, because its frames start before the mod's work in them.
            FrameLog.Attach();
#endif
            harmony.PatchAll(typeof(ModEntry).Assembly);
            ForecastFeed.Attach();
            Failsafe.Attempt(() => Reports.Set(false));
            RunManager.Instance.RunStarted += _ => Failsafe.Run(OtherMods.StartRun);
            // The key can bring the mod back later in the run, so this happens even while it is off.
            RunManager.Instance.RunStarted += _ => Failsafe.Attempt(HoveredCard.Follow);
            ModelReader.CompileAhead();
            Window window = ((SceneTree)Engine.GetMainLoop()).Root;
            window.SizeChanged += OnResized;
            Failsafe.Attempt(() => SettingsRow.Attach(harmony, true));
            Failsafe.Attempt(() => ReportQuestion.Attach(harmony));
            Failsafe.Attempt(RestoreSwitch);
            // Last, so the key can't bring back a mod that never finished loading.
            window.WindowInput += OnInput;
            Log.Info("[VanillaPlusUI] Initialized.");
        }
        catch (Exception ex)
        {
            Failsafe.Trip(ex, ErrorEffect.NotLoaded);
            Failsafe.Attempt(() => harmony.UnpatchAll(harmony.Id));
            // The settings then show only the box for reports, so the report of this error can still go out.
            if (Reports.IsOffered)
                Failsafe.Attempt(() => SettingsRow.Attach(harmony, false));
        }
    }

    /// <summary>
    ///     Does what the key and the tickbox do, and remembers it for the next session.
    /// </summary>
    internal static void Switch()
    {
        bool isOn = Failsafe.Tripped || !ForecastDisplay.IsOn;

        if (Failsafe.Tripped)
            Failsafe.Arm(PutOn);
        else
            Failsafe.Run(ForecastDisplay.Toggle);

        Failsafe.Attempt(SettingsRow.Refresh);
        Failsafe.Attempt(() => saved.Save(isOn));
    }

    private static void RestoreSwitch()
    {
        if (saved.IsOn == false)
            ForecastDisplay.StartOff();
    }

    /// <summary>
    ///     Reads the window's input without taking it from the game.
    /// </summary>
    private static void OnInput(InputEvent input)
    {
        if (input is InputEventKey
            {
                Pressed: true, Echo: false, Keycode: SWITCH,
            })
            Switch();
    }

    /// <summary>
    ///     Draws every bar's marks again after the game has moved the fight to fit the window. While it
    ///     moves the fight, the game also changes its own scale, which raises the same event again.
    /// </summary>
    private static void OnResized()
    {
        Callable.From(() => Failsafe.Run(ForecastDisplay.RefreshAll)).CallDeferred();
    }

    private static void PutOn()
    {
        ForecastFeed.Attach();
        ForecastDisplay.AddAll();
        Log.Info("[VanillaPlusUI] Switched on again after an error.");
    }

    private static void PutBack()
    {
        // The key must not bring back a card that you have let go of since, or one that caused the error.
        Failsafe.Attempt(ForecastFeed.EndPreview);
        Failsafe.Attempt(ForecastFeed.Detach);
        Failsafe.Attempt(ForecastDisplay.Remove);
        Failsafe.Attempt(SettingsRow.Refresh);
    }
}
