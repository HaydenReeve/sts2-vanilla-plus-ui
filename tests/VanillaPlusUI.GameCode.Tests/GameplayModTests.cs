using System;
using System.Collections.Generic;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;

using Shouldly;

using VanillaPlusUI.Forecast.Fights;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Plays rounds beside a mod in the game's own list, whose manifest says whether it changes
///     gameplay. Its patches are those of <see cref="OtherMod"/>.
/// </summary>
public sealed class GameplayModTests : IDisposable
{
    public void Dispose()
    {
        OtherMod.Changes = "";
        ListedMod.Remove();
    }

    [GameTheory]
    [InlineData(typeof(StrikeIronclad), "weak")]
    [InlineData(typeof(StrikeIronclad), "attack")]
    [InlineData(typeof(DefendIronclad), "block")]
    public void APatchOfACosmeticModLeavesThePreview(Type type, string changes)
    {
        ListedMod.Add(false);
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, type);
        OtherMod.Changes = changes;

        Comparison comparison = fight.Play(card, fight.TargetFor(card));

        comparison.Refused.ShouldBeNull();
        comparison.Unread.ShouldBeEmpty();
    }

    /// <summary>
    ///     A manifest without the field reads as one that says so.
    /// </summary>
    [GameTheory]
    [InlineData(typeof(StrikeIronclad), "weak", true)]
    [InlineData(typeof(DefendIronclad), "block", true)]
    [InlineData(typeof(DefendIronclad), "block", null)]
    public void APatchOfAGameplayModIsSeen(Type type, string changes, bool? affectsGameplay)
    {
        ListedMod.Add(affectsGameplay);
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, type);
        OtherMod.Changes = changes;

        fight.Play(card, fight.TargetFor(card)).Refused.ShouldNotBeNull();
    }

    [GameFact]
    public void NoPatchIsReadWithoutAGameplayMod()
    {
        ListedMod.Add(false);
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, typeof(StrikeIronclad));

        fight.Play(card, fight.TargetFor(card));

        GameplayMods.Any.ShouldBeFalse();
        OtherMods.HasRead.ShouldBeFalse();
    }

    [GameFact]
    public void PatchesAreReadWithAGameplayMod()
    {
        ListedMod.Add(true);
        using Fight fight = new();
        CardModel card = fight.Add(PileType.Hand, typeof(StrikeIronclad));

        fight.Play(card, fight.TargetFor(card));

        OtherMods.HasRead.ShouldBeTrue();
    }
}

/// <summary>
///     Puts the patches of <see cref="OtherMod"/> in the game's list of mods.
/// </summary>
internal static class ListedMod
{
    private static List<Mod> All => (List<Mod>)AccessTools.Field(typeof(ModManager), "_mods").GetValue(null)!;

    /// <summary>
    ///     Adds the mod with what its manifest says, or without a word on it.
    /// </summary>
    public static void Add(bool? affectsGameplay)
    {
        Headless.Start();
        ModManifest manifest = new() { id = "OtherMod", name = "Other Mod" };
        if (affectsGameplay is not null)
            manifest.affectsGameplay = affectsGameplay.Value;

        All.Add(
            new Mod
            {
                path = "no-folder-here",
                state = ModLoadState.Loaded,
                manifest = manifest,
                assemblies = [typeof(OtherMod).Assembly],
            }
        );
    }

    /// <summary>Takes every mod out again.</summary>
    public static void Remove()
    {
        All.Clear();
    }
}
