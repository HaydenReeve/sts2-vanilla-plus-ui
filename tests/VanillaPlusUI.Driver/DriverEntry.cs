using System;
using System.Linq;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.AutoSlay.Scenarios;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Starts the game's own scenario runner, which the release build leaves switched off. The runner
///     plays the script named by <c>--scenario</c> and quits.
/// </summary>
[ModInitializer(nameof(Initialize))]
public static class DriverEntry
{
    /// <summary>
    ///     Whether this copy of the game has Vanilla+ UI. In co-op only the host does, and a method that
    ///     names one of its types throws on the others.
    /// </summary>
    internal static bool HasDisplay => ModManager.GetLoadedMods().Any(m => m.manifest?.id == "VanillaPlusUI");

    /// <summary>
    ///     Runs once during Slay the Spire 2 mod initialization.
    /// </summary>
    public static void Initialize()
    {
        if (!CommandLineHelper.HasArg("scenario"))
            return;

        // The desktop pointer must not hover a card or an enemy while the script runs.
        ((SceneTree)Engine.GetMainLoop()).Root.GuiDisableInput = true;
        new Harmony("VanillaPlusUI.Driver").PatchAll(typeof(DriverEntry).Assembly);
        // The co-op runner opens the main menu itself, and the game counts opening it twice as an error.
        if (MultiplayerScenarioRunner.IsRequested)
            NGame.Instance!.StartOnMainMenu = false;

        ScenarioRunner.StartFromCommandLine();
    }
}

/// <summary>
///     Starts the run as the character <c>--character</c> names, because the game's scenario runner
///     always plays Ironclad.
/// </summary>
[HarmonyPatch(typeof(NGame), nameof(NGame.StartNewSingleplayerRun))]
internal static class CharacterPatch
{
    // Harmony calls it by reflection.
    // ReSharper disable once UnusedMember.Local
    private static void Prefix(ref Player player)
    {
        if (CommandLineHelper.GetValue("character") is not
            { } id)
            return;

        CharacterModel character = ModelDb.AllCharacters.FirstOrDefault(c => c.Id.Entry == id)
            ?? throw new ArgumentException($"No character is called {id}.");
        player = Player.CreateForNewRun(character, player.UnlockState, player.NetId);
    }
}
