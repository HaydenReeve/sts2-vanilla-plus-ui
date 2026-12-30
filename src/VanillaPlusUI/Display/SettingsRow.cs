using System;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;

using VanillaPlusUI.Core.Display;

namespace VanillaPlusUI.Display;

/// <summary>
///     The mod's tickboxes in the game's General settings. One does what the key does, because a
///     controller has no key for it. The other lets the mod send its wrong forecasts, and is there
///     only when they have somewhere to go.
/// </summary>
internal static class SettingsRow
{
    /// <summary>
    ///     The mod's name, which reads the same in every language.
    /// </summary>
    private const string LABEL = "Vanilla+ UI";

    /// <summary>
    ///     The node name of the switch's row.
    /// </summary>
    private const string SWITCH = "VanillaPlusUI";

    /// <summary>
    ///     The game's plain tickbox. Unlike those in the game's own rows, it doesn't change a setting.
    /// </summary>
    private const string TICKBOX = "res://scenes/screens/settings_tickbox.tscn";

    /// <summary>
    ///     The switch's box on the newest screen. The game makes a screen for its menu and one for each
    ///     run, and frees the last one first.
    /// </summary>
    private static NTickbox? tickbox;

    /// <summary>
    ///     Adds the rows to every settings screen that the game makes. They are apart from the other
    ///     patches, so a game update that breaks them costs only the rows.
    /// </summary>
    public static void Attach(Harmony harmony)
    {
        _ = harmony.Patch(
            AccessTools.Method(typeof(NSettingsScreen), nameof(NSettingsScreen._Ready)),
            postfix: new HarmonyMethod(typeof(SettingsRow), nameof(AfterReady))
        );
    }

    /// <summary>
    ///     Ticks or empties the tickbox on screen to match the forecast.
    /// </summary>
    public static void Refresh()
    {
        if (GodotObject.IsInstanceValid(tickbox))
            tickbox.IsTicked = ForecastDisplay.IsOn;
    }

    // Harmony needs this name.
    // ReSharper disable once InconsistentNaming
    private static void AfterReady(NSettingsScreen __instance)
    {
        ModEntry.Failsafe.Attempt(() => AddSwitch(PageOf(__instance)));
        if (ModEntry.Reports.IsOffered)
            ModEntry.Failsafe.Attempt(() => AddReports(PageOf(__instance)));
    }

    /// <summary>
    ///     Makes the tooltip of the tickbox for reports, in <paramref name="phrases"/>.
    /// </summary>
    internal static HoverTip TipOf(TipPhrases phrases)
    {
        // The game takes a title only from its own table of texts, and only its own code can set these two.
        object tip = default(HoverTip);
        _ = AccessTools.PropertySetter(typeof(HoverTip), nameof(HoverTip.Title)).Invoke(tip, [phrases.SendReports]);
        _ = AccessTools
            .PropertySetter(typeof(HoverTip), nameof(HoverTip.Description))
            .Invoke(tip, [phrases.SendReportsDetails]);
        return (HoverTip)tip;
    }

    private static NSettingsPanel PageOf(NSettingsScreen screen)
    {
        return screen.GetNode<NSettingsPanel>("%GeneralSettings");
    }

    private static void AddSwitch(NSettingsPanel page)
    {
        (_, tickbox) = Add(page, SWITCH, LABEL, "Modding", ModEntry.Switch);
        Refresh();
    }

    private static void AddReports(NSettingsPanel page)
    {
        TipPhrases phrases = TipPhrases.In(LocManager.Instance.Language);
        (Control row, NTickbox box) = Add(
            page,
            "VanillaPlusUIReports",
            phrases.SendReports,
            SWITCH,
            () => ModEntry.Failsafe.Attempt(ModEntry.Reports.Switch)
        );

        // The game's own rows open their tooltips only for the mouse. This one says what the player agrees to,
        // so it opens for a controller too.
        HoverTip tip = TipOf(phrases);
        row.MouseEntered += Open;
        row.MouseExited += Close;
        box.FocusEntered += Open;
        box.FocusExited += Close;
        ModEntry.Reports.Restore();
        box.IsTicked = ModEntry.Reports.IsOn;

        void Open()
        {
            // The text is long, and this alignment moves the tooltip up when it would leave the screen.
            ModEntry.Failsafe.Attempt(() => NHoverTipSet
                .CreateAndShow(row, tip)
                ?.SetAlignmentBelow(NSettingsScreen.GetSettingTipPosition(row))
            );
        }

        void Close()
        {
            ModEntry.Failsafe.Attempt(() => NHoverTipSet.Remove(row));
        }
    }

    /// <summary>
    ///     Adds a row named <paramref name="name"/>, whose tickbox does <paramref name="toggled"/>, below
    ///     the row named <paramref name="above"/>.
    /// </summary>
    private static (Control Row, NTickbox Box) Add(
        NSettingsPanel page,
        string name,
        string text,
        string above,
        Action toggled
    )
    {
        // The game's script makes each row a plain control to C#.
        Control other = page.Content.GetNode<Control>("ShowRunTimer");
        MarginContainer row = new() { Name = name, CustomMinimumSize = other.CustomMinimumSize };
        foreach (string side in (string[])["margin_left", "margin_top", "margin_right", "margin_bottom"])
            row.AddThemeConstantOverride(side, other.GetThemeConstant(side));

        MegaRichTextLabel label = (MegaRichTextLabel)other.GetNode("Label").Duplicate();
        NTickbox box = MakeTickbox();
        row.AddChild(label);
        row.AddChild(box);

        Node divider = page.Content.GetNode("ShowTimerDivider").Duplicate();
        int place = page.Content.GetNode(above).GetIndex() + 1;
        page.Content.AddChild(divider);
        page.Content.MoveChild(divider, place);
        page.Content.AddChild(row);
        page.Content.MoveChild(row, place + 1);

        label.Text = text;
        Follow(box, toggled);
        // The page has already measured its rows and linked them for a controller, so it does both again.
        _ = page.Call(NSettingsPanel.MethodName.UpdateNavigation);
        _ = page.CallDeferred(NSettingsPanel.MethodName.RefreshSize);
        return (row, box);
    }

    private static NTickbox MakeTickbox()
    {
        Control scene = ResourceLoader.Load<PackedScene>(TICKBOX).Instantiate<Control>();
        NTickbox box = new()
        {
            Name = "SettingsTickbox",
            CustomMinimumSize = scene.CustomMinimumSize,
            SizeFlagsHorizontal = scene.SizeFlagsHorizontal,
            FocusMode = scene.FocusMode,
            MouseFilter = scene.MouseFilter,
        };

        foreach (Node part in scene.GetChildren())
        {
            scene.RemoveChild(part);
            part.Owner = null;
            box.AddChild(part);
            // The tickbox finds its picture by a name that is unique among what it owns.
            part.Owner = box;
        }

        scene.Free();
        return box;
    }

    private static void Follow(NTickbox box, Action toggled)
    {
        NSelectionReticle reticle = box.GetNode<NSelectionReticle>("SelectionReticle");
        box.FocusEntered += () =>
        {
            if (NControllerManager.Instance!.IsUsingDirectionalNavigation)
                reticle.OnSelect();
        };
        box.FocusExited += reticle.OnDeselect;
        _ = box.Connect(NTickbox.SignalName.Toggled, Callable.From<NTickbox>(_ => toggled()));
    }
}
