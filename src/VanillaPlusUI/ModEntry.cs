using System;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

using VanillaPlusUI.Core;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI;

/// <summary>
///     Entry point the game calls when it loads the mod. It also holds the two ways out of the mod
///     during play: the failsafe, and a key that switches the forecast off and on.
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    /// <summary>
    ///     The game reads F9 only in its trailer mode. F8 is free in the game, but other mods use it.
    /// </summary>
    private const Key SWITCH = Key.F9;

    /// <summary>
    ///     Everything of the mod's that the game calls runs through this.
    /// </summary>
    internal static Failsafe Failsafe { get; } = new(
        PutBack,
        action => Callable.From(action).CallDeferred(),
        message => Log.Warn($"[VanillaPlusUI] {message}")
    );

    /// <summary>
    ///     Runs once during Slay the Spire 2 mod initialization.
    /// </summary>
    public static void Initialize()
    {
        Harmony harmony = new("VanillaPlusUI");

        try
        {
            harmony.PatchAll(typeof(ModEntry).Assembly);
            ((SceneTree)Engine.GetMainLoop()).Root.WindowInput += OnInput;
            ForecastFeed.Attach();
            ForecastLog.Attach();
            Log.Info("[VanillaPlusUI] Initialized.");
        }
        catch (Exception ex)
        {
            Failsafe.Trip(ex);
            Failsafe.Attempt(() => harmony.UnpatchAll(harmony.Id));
        }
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
            Failsafe.Run(ForecastDisplay.Toggle);
    }

    private static void PutBack()
    {
        Failsafe.Attempt(ForecastFeed.Detach);
        Failsafe.Attempt(ForecastDisplay.Remove);
        ((SceneTree)Engine.GetMainLoop()).Root.WindowInput -= OnInput;
    }
}
