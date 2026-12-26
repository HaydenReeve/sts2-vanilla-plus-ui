using System;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;

using Shouldly;

using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast.Fights;

using Xunit;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     What the tooltip calls a rule of the run that another mod adds.
/// </summary>
public sealed class ArtTests : IDisposable
{
    private static readonly Harmony harmony = new("VanillaPlusUI.GameCode.Tests.ArtTests");

    /// <summary>
    ///     Whether the mod's text files have a title for the rule.
    /// </summary>
    private static bool hasTitle;

    public void Dispose()
    {
        harmony.UnpatchAll(harmony.Id);
        ListedMod.Remove();
        GameplayMods.Refresh();
    }

    /// <summary>
    ///     A rule goes by its title. Without one it goes by the name of its mod, and never by a name made
    ///     from its identifier.
    /// </summary>
    [GameTheory]
    [InlineData(true, "modifiers: CHARM_RULE.title")]
    [InlineData(false, "Other Mod")]
    public void AModsRuleHasItsTitleOrTheNameOfItsMod(bool titled, string name)
    {
        ListedMod.Add(true);
        GameplayMods.Refresh();
        hasTitle = titled;
        harmony.Patch(
            AccessTools.Method(typeof(LocString), nameof(LocString.Exists), []),
            postfix: new HarmonyMethod(typeof(ArtTests), nameof(Exists))
        );
        harmony.Patch(
            AccessTools.Method(typeof(LocString), nameof(LocString.GetFormattedText)),
            postfix: new HarmonyMethod(typeof(ArtTests), nameof(Text))
        );
        string rule = ModelDb.GetId(RuleTests.Added.Single()).ToString();

        Art.TitleOf(rule).ShouldBe(name);
        Art.NameOf(rule).ShouldBe(name);
        // Code that a mod changes belongs to no model.
        Art.TitleOf("Damage").ShouldBeNull();
    }

    private static void Exists(out bool __result)
    {
        __result = hasTitle;
    }

    private static void Text(LocString __instance, out string __result)
    {
        __result = $"{__instance.LocTable}: {__instance.LocEntryKey}";
    }
}
