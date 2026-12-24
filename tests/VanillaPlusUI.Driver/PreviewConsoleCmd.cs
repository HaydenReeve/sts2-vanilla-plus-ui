using System;
using System.Linq;

using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Previews a card without hovering it, and logs what the round would come to.
/// </summary>
public sealed class PreviewConsoleCmd : AbstractConsoleCmd
{
    /// <inheritdoc/>
    public override string CmdName => "preview";

    /// <inheritdoc/>
    public override string Args => "<card:int|end> [creature:int]";

    /// <inheritdoc/>
    public override string Description => "Shows the round as if a card in your hand had been played.";

    /// <inheritdoc/>
    public override bool IsNetworked => false;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (args is ["end"])
        {
            ForecastFeed.EndPreview();
            return new CmdResult(true, "Back to the round without a card.");
        }

        CardModel? card = args.Length > 0 && int.TryParse(args[0], out int place)
            ? issuingPlayer?.PlayerCombatState?.Hand.Cards.ElementAtOrDefault(place)
            : null;
        Creature? target = args.Length > 1 && int.TryParse(args[1], out int creature)
            ? issuingPlayer?.Creature.CombatState?.Creatures.ElementAtOrDefault(creature)
            : null;
        if (card is null || (args.Length > 1 && target is null))
            return new CmdResult(false, $"Usage, during a fight: {CmdName} {Args}");

        ForecastFeed.Preview(card, target);
        Report(card, target);
        return new CmdResult(true, $"Previewing {card.Id}.");
    }

    private static void Report(CardModel card, Creature? target)
    {
        if (ForecastService.StartPreview(card, target) is not
            { } run)
            return;

        ForecastService.Advance(run, TimeSpan.MaxValue);
        string outcome = run.Result is
            { } result
            ? string.Join(", ", result.Creatures.Values.Select(c => c.Likeliest.Hp))
            : $"not previewed, because of {run.NotPreviewed}";
        Log.Info($"[Driver] {card.Id}: {outcome}");
    }
}
