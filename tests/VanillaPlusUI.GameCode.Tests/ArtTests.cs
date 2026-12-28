using System;
using System.Linq;
using System.Runtime.CompilerServices;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;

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
        string rule = ModelDb.GetId(RuleTests.Added[0]).ToString();

        Art.TitleOf(rule).ShouldBe(name);
        Art.NameOf(rule).ShouldBe(name);
        // Code that a mod changes belongs to no model.
        Art.TitleOf("Damage").ShouldBeNull();
    }

    /// <summary>
    ///     A null texture is never usable.
    /// </summary>
    [GameFact]
    public void ANullTextureIsNotUsable()
    {
        Art.IsUsable(null).ShouldBeFalse();
    }

    /// <summary>
    ///     A missing texture logs a warning and returns <see cref="Art.Missing"/>.
    /// </summary>
    [GameFact]
    public void AMissingTextureReturnsFallbackAndLogs()
    {
        Headless.Start();
        _ = harmony.Patch(
            AccessTools.Method(typeof(ResourceLoader), nameof(ResourceLoader.Exists), [typeof(string), typeof(string)]),
            prefix: new HarmonyMethod(typeof(ArtTests), nameof(DoesNotExist))
        );
        _ = harmony.Patch(
            AccessTools.Method(typeof(Image), nameof(Image.CreateEmpty)),
            prefix: new HarmonyMethod(typeof(ArtTests), nameof(NoImage))
        );
        _ = harmony.Patch(
            AccessTools.Method(typeof(ImageTexture), nameof(ImageTexture.CreateFromImage)),
            prefix: new HarmonyMethod(typeof(ArtTests), nameof(SentinelImageTexture))
        );

        Texture2D loaded = Art.Load("ui/emote/does_not_exist_for_test.png");

        _ = loaded.ShouldNotBeNull();
        ReferenceEquals(loaded, Art.Missing).ShouldBeTrue();
        Headless.Problems.ShouldContain(p => p.Contains("does_not_exist_for_test.png"));
    }

    /// <summary>
    ///     Broken power, orb, relic, and card icons return null and log once per model ID.
    /// </summary>
    [GameFact]
    public void ABrokenModelIconReturnsNullAndLogsOnce()
    {
        Headless.Start();
        _ = harmony.Patch(
            AccessTools.PropertyGetter(typeof(PowerModel), nameof(PowerModel.Icon)),
            prefix: new HarmonyMethod(typeof(ArtTests), nameof(ThrowBrokenIcon))
        );
        _ = harmony.Patch(
            AccessTools.PropertyGetter(typeof(OrbModel), nameof(OrbModel.Icon)),
            prefix: new HarmonyMethod(typeof(ArtTests), nameof(ReturnNullIcon))
        );
        _ = harmony.Patch(
            AccessTools.PropertyGetter(typeof(RelicModel), nameof(RelicModel.Icon)),
            prefix: new HarmonyMethod(typeof(ArtTests), nameof(ThrowBrokenIcon))
        );
        _ = harmony.Patch(
            AccessTools.PropertyGetter(typeof(CardModel), nameof(CardModel.Portrait)),
            prefix: new HarmonyMethod(typeof(ArtTests), nameof(ReturnNullIcon))
        );

        (string Source, Term Term)[] cases =
        [
            (ModelDb.GetId<PoisonPower>().ToString(), new Term(ModelDb.GetId<PoisonPower>().ToString(), -3)),
            (ModelDb.GetId<FrostOrb>().ToString(), new Term(ModelDb.GetId<FrostOrb>().ToString(), 2)),
            (ModelDb.GetId<Anchor>().ToString(), new Term(ModelDb.GetId<Anchor>().ToString(), 10)),
            (ModelDb.GetId<StrikeIronclad>().ToString(),
                new Term(ModelDb.GetId<StrikeIronclad>().ToString(), -6) { ShowsCard = true }),
        ];

        foreach ((string source, Term term) in cases)
        {
            Art.IconOf(term).ShouldBeNull();
            Art.IconOf(term).ShouldBeNull();
            Headless.Problems.Count(p => p.Contains(source)).ShouldBe(1);
        }
    }

    private static bool DoesNotExist(out bool __result)
    {
        __result = false;
        return false;
    }

    private static bool NoImage(out Image? __result)
    {
        __result = null;
        return false;
    }

    private static bool SentinelImageTexture(out ImageTexture __result)
    {
        __result = (ImageTexture)RuntimeHelpers.GetUninitializedObject(typeof(ImageTexture));
        return false;
    }

    private static bool ReturnNullIcon(out Texture2D? __result)
    {
        __result = null;
        return false;
    }

    private static bool ThrowBrokenIcon()
    {
        throw new InvalidOperationException("broken icon");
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
