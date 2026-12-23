using HarmonyLib;

using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;

using VanillaPlusUI.Display;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Switches between the forecast's layout and the plain game during a fight, on every copy that
///     has the display. The bare layout sets nothing out, which shows that the marks on the shield and
///     the bar need no layout.
/// </summary>
public sealed class LayoutConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "layout";

    /// <inheritdoc/>
    public override string Args => "<a|bare|vanilla>";

    /// <inheritdoc/>
    public override string Description => "Switches between the forecast's layout and the plain game.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (args is not ["a" or "bare" or "vanilla"])
            return new CmdResult(false, $"Usage: {CmdName} {Args}");

        if (DriverEntry.HasDisplay)
            Use(args[0]);

        return new CmdResult(true, $"Layout {args[0]}.");
    }

    private static void Use(string name)
    {
        Harmony harmony = new("VanillaPlusUI.Driver.Layout");
        harmony.UnpatchAll(harmony.Id);

        if (name == "bare")
        {
            harmony.Patch(
                AccessTools.Method(typeof(Layout), nameof(Layout.Place)),
                new HarmonyMethod(typeof(LayoutConsoleCmd), nameof(SkipPlace))
            );
        }

        ForecastDisplay.Use(name == "vanilla" ? null : new Layout());
    }

    private static bool SkipPlace()
    {
        return false;
    }
}
