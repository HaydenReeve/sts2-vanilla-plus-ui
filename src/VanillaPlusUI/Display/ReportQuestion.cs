using System;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Display;

using Timer = Godot.Timer;

namespace VanillaPlusUI.Display;

/// <summary>
///     Asks once, in the game's own question box on the main menu, whether the mod may report what
///     goes wrong in it. It asks only a player who has never ticked or unticked the settings' box for
///     that.
/// </summary>
internal static class ReportQuestion
{
    /// <summary>
    ///     The seconds between checks that nothing covers the menu. The first check waits too, because the
    ///     game can open its own boxes right after the menu.
    /// </summary>
    private const double LOOK = 0.5;

    /// <summary>
    ///     The seconds before the Yes and No buttons respond. A controller's button says yes wherever the
    ///     focus is, so a press meant for the menu could agree to something unread.
    /// </summary>
    private const double READ = 1;

    /// <summary>
    ///     The open question, until something else replaces it.
    /// </summary>
    private static NGenericPopup? open;

    /// <summary>
    ///     Adds the question to every main menu that the game makes. It is apart from the other patches,
    ///     so a game update that breaks it costs only the question.
    /// </summary>
    public static void Attach(Harmony harmony)
    {
        _ = harmony.Patch(
            AccessTools.Method(typeof(NMainMenu), nameof(NMainMenu._Ready)),
            postfix: new HarmonyMethod(typeof(ReportQuestion), nameof(AfterReady))
        );
        _ = harmony.Patch(
            AccessTools.Method(typeof(NModalContainer), nameof(NModalContainer.Add)),
            new HarmonyMethod(typeof(ReportQuestion), nameof(GiveWay))
        );
        _ = harmony.Patch(
            AccessTools.Method(typeof(NSubmenuStack), nameof(NSubmenuStack.Push)),
            new HarmonyMethod(typeof(ReportQuestion), nameof(GiveWay))
        );
    }

    /// <summary>
    ///     Returns the text of the question in <paramref name="phrases"/>, with the name of the tickbox in
    ///     the game's gold.
    /// </summary>
    internal static string DetailsOf(TipPhrases phrases)
    {
        return string.Format(phrases.AskForReportsDetails, $"[gold]{phrases.SendReports}[/gold]");
    }

    // Harmony needs this name.
    // ReSharper disable once InconsistentNaming
    private static void AfterReady(NMainMenu __instance)
    {
        ModEntry.Failsafe.Attempt(() => WaitOn(__instance));
    }

    /// <summary>
    ///     Checks <paramref name="menu"/> until nothing covers it, then asks. The menu stays on the screen
    ///     while a saved run loads, so a run in progress holds the question back too.
    /// </summary>
    private static void WaitOn(NMainMenu menu)
    {
        if (!ModEntry.Reports.IsUndecided)
            return;

        Timer timer = new() { WaitTime = LOOK, OneShot = true, Autostart = true };
        timer.Timeout += () => ModEntry.Failsafe.Attempt(Look);
        menu.AddChild(timer);

        void Look()
        {
            if (RunManager.Instance.IsInProgress
                || NGame.Instance!.Transition.InTransition
                || !ActiveScreenContext.Instance.IsCurrent(menu))
                timer.Start();
            else if (ModEntry.Reports.IsUndecided)
                Ask();
        }
    }

    /// <summary>
    ///     Opens the question over the main menu. It saves a no first, so every way out but Yes leaves the
    ///     reports off. It skips the question when the save fails, which would otherwise bring it back at
    ///     each launch.
    /// </summary>
    private static void Ask()
    {
        if (!ModEntry.Reports.Decline()
            || NGenericPopup.Create() is not
                { } box)
            return;

        OrClose(
            box,
            () =>
            {
                NModalContainer.Instance!.Add(box);
                Fill(box.GetNode<NVerticalPopup>("VerticalPopup"));
            }
        );
        open = box;
    }

    private static void Fill(NVerticalPopup popup)
    {
        TipPhrases phrases = TipPhrases.In(LocManager.Instance.Language);
        popup.SetText(phrases.AskForReports, DetailsOf(phrases));
        popup.InitYesButton(
            new LocString("main_menu_ui", "GENERIC_POPUP.confirm"),
            _ => ModEntry.Failsafe.Attempt(Accept)
        );
        popup.InitNoButton(new LocString("main_menu_ui", "GENERIC_POPUP.cancel"), _ => { });

        popup.YesButton.Disable();
        popup.NoButton.Disable();
        popup.GetTree().CreateTimer(READ).Timeout += () => ModEntry.Failsafe.Attempt(() => LetAnswer(popup));
    }

    private static void LetAnswer(NVerticalPopup popup)
    {
        if (!GodotObject.IsInstanceValid(popup))
            return;

        OrClose(
            popup,
            () =>
            {
                popup.YesButton.Enable();
                popup.NoButton.Enable();
            }
        );
    }

    /// <summary>
    ///     Runs <paramref name="work"/>, and closes the question that holds <paramref name="part"/> when
    ///     it throws. A box whose answers don't work would lock the player out of the menu.
    /// </summary>
    private static void OrClose(Node part, Action work)
    {
        try
        {
            work();
        }
        catch (Exception)
        {
            NModalContainer.Instance?.ClearIfOpen(part);
            throw;
        }
    }

    /// <summary>
    ///     Closes the question when the game opens something else, such as the screens of a Steam invite.
    ///     The game drops any box of its own that comes while another is open.
    /// </summary>
    private static void GiveWay()
    {
        ModEntry.Failsafe.Attempt(() =>
            {
                if (GodotObject.IsInstanceValid(open))
                    NModalContainer.Instance?.ClearIfOpen(open);
                open = null;
            }
        );
    }

    private static void Accept()
    {
        ModEntry.Reports.Switch();
        SettingsRow.Refresh();
    }
}
