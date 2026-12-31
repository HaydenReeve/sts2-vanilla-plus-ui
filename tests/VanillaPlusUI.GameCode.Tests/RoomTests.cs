using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Nodes.Combat;

using Shouldly;

using VanillaPlusUI.Display;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     How far a line reaches before another bar stops it. The bars are stand-ins that sit where a
///     screenshot of a fight has them, in its pixels.
/// </summary>
public sealed class RoomTests : IDisposable
{
    /// <summary>
    ///     The screenshot's pixels for one pixel of a bar.
    /// </summary>
    private const float SCALE = 1.8f;

    private static readonly Harmony harmony = new("VanillaPlusUI.GameCode.Tests.RoomTests");

    private static readonly Dictionary<object, Rect2> areas = new();
    private static readonly HashSet<object> hidden = new();

    private readonly List<BarMarks> added = new();

    private static List<BarMarks> Bars =>
        (List<BarMarks>)AccessTools.Field(typeof(ForecastDisplay), "bars").GetValue(null)!;

    public RoomTests()
    {
        Patch(AccessTools.Method(typeof(CanvasItem), nameof(CanvasItem.GetGlobalTransformWithCanvas)), nameof(Placed));
        Patch(AccessTools.PropertyGetter(typeof(Control), nameof(Control.Size)), nameof(Sized));
        Patch(AccessTools.Method(typeof(CanvasItem), nameof(CanvasItem.GetViewportRect)), nameof(Screen));
        Patch(AccessTools.Method(typeof(CanvasItem), nameof(CanvasItem.IsVisibleInTree)), nameof(Visible));
        Patch(AccessTools.Method(typeof(Node), nameof(Node.IsInsideTree)), nameof(Inside));
        Patch(AccessTools.PropertyGetter(typeof(Node), nameof(Node.Owner)), nameof(Unowned));
    }

    public void Dispose()
    {
        added.ForEach(b => Bars.Remove(b));
        areas.Clear();
        hidden.Clear();
        harmony.UnpatchAll(harmony.Id);
    }

    /// <summary>
    ///     A Byrdpip stands right of you with a bar that the game never shows. Osty's bar is a row higher.
    /// </summary>
    [GameFact]
    public void YourLineGoesPastABarThatTheGameDoesNotShow()
    {
        using Fight fight = new();
        Creature byrdpip = PlayerCmd.AddPet<Byrdpip>(fight.Me).GetAwaiter().GetResult();
        _ = fight.SummonOsty(1);
        BarMarks yours = Add(fight.You, new Rect2(597f, 1027f, 378f, 20f));
        BarMarks birds = Add(byrdpip, new Rect2(728f, 1045f, 338f, 20f));
        _ = Add(fight.Me.Osty!, new Rect2(1033f, 886f, 462f, 20f));

        // The game turns off the bar of a creature that nothing can target.
        byrdpip.Monster!.IsInteractable.ShouldBeFalse();
        _ = hidden.Add(birds.Bar);
        EndOfLine(yours).ShouldBe(1296.8f, 0.5f);

        hidden.Clear();
        EndOfLine(yours).ShouldBe(713.6f, 0.5f);
    }

    /// <summary>
    ///     Where a line such as <c>+6 -12 = -6</c> ends beside the bar of <paramref name="marks"/>.
    /// </summary>
    private static float EndOfLine(BarMarks marks)
    {
        float room = (float)AccessTools.Method(typeof(ForecastDisplay), "RoomFor").Invoke(null, [marks])!;
        LineLayout line = LineLayout.Of(
            [new TermWidth(38f, 20f, 0f), new TermWidth(38f, 32f, 0f)],
            new ResultWidth(30f, 0f),
            false,
            room,
            LineSize.Beside
        );
        return areas[marks.Bar.HpBarContainer].End.X + ((line.Slot + line.SlotWidth) * SCALE);
    }

    private BarMarks Add(Creature creature, Rect2 area)
    {
        NHealthBar bar = Empty<NHealthBar>();
        Control container = Empty<Control>();
        _ = AccessTools.PropertySetter(typeof(NHealthBar), nameof(NHealthBar.HpBarContainer)).Invoke(bar, [container]);
        areas[container] = area;

        BarMarks marks = Empty<BarMarks>();
        AccessTools.Field(typeof(BarMarks), "<Bar>k__BackingField").SetValue(marks, bar);
        AccessTools.Field(typeof(BarMarks), "<Creature>k__BackingField").SetValue(marks, creature);
        Bars.Add(marks);
        added.Add(marks);
        return marks;
    }

    private static T Empty<T>()
    {
        return (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    }

    private static void Patch(MethodInfo original, string replacement)
    {
        _ = harmony.Patch(original, new HarmonyMethod(typeof(RoomTests), replacement));
    }

    private static bool Placed(CanvasItem __instance, out Transform2D __result)
    {
        __result = new Transform2D(new Vector2(SCALE, 0f), new Vector2(0f, SCALE), areas[__instance].Position);
        return false;
    }

    private static bool Sized(Control __instance, out Vector2 __result)
    {
        __result = areas[__instance].Size / SCALE;
        return false;
    }

    private static bool Screen(out Rect2 __result)
    {
        __result = new Rect2(0f, 0f, 2600f, 1440f);
        return false;
    }

    private static bool Visible(CanvasItem __instance, out bool __result)
    {
        __result = !hidden.Contains(__instance);
        return false;
    }

    private static bool Unowned(out Node? __result)
    {
        __result = null;
        return false;
    }

    private static bool Inside(out bool __result)
    {
        __result = true;
        return false;
    }
}
