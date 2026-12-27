using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization;

using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Puts the game in another language during a fight. The game's own menu does it only outside a
///     run.
/// </summary>
public sealed class LanguageConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "language";

    /// <inheritdoc/>
    public override string Args => "<code>";

    /// <inheritdoc/>
    public override string Description => "Changes the game's language, such as to zhs, and draws the forecast again.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (args is not [{ } code] || !LocManager.Languages.Contains(code))
            return new CmdResult(false, $"Usage: {CmdName} {Args}");

        LocManager.Instance.SetLanguage(code);
        if (DriverEntry.HasDisplay)
            Redraw();

        return new CmdResult(true, $"Language {code}.");
    }

    private static void Redraw()
    {
        ForecastFeed.Restart();
    }
}
