using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

using Godot;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Saves.Runs;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Debug and play-test builds only: logs the forecast as the players' turn ends, then whether the
///     game did what it said. It also logs why a card has no preview, once for each reason in a fight.
/// </summary>
internal static class ForecastLog
{
    /// <summary>
    ///     The last method that this thread found a mod to change.
    /// </summary>
    [ThreadStatic]
    private static MethodBase? changed;

    private static PendingForecast? pending;

    /// <summary>
    ///     Where the reading of the last card stopped, or <see langword="null"/> when it didn't.
    /// </summary>
    private static string? stop;

    private static readonly HashSet<string> told = [];

    /// <summary>
    ///     Why each rule or relic of another mod was last found to do something in the round. The
    ///     background thread writes here as well.
    /// </summary>
    private static readonly ConcurrentDictionary<AbstractModel, string> reasons = new(
        ReferenceEqualityComparer.Instance
    );

    /// <summary>A number as long as a Steam ID.</summary>
    private static readonly Regex longNumber = new(@"\d{12}");

    /// <summary>
    ///     The cards whose question mark has had its place logged in this fight.
    /// </summary>
    private static readonly HashSet<ModelId> placed = [];

    /// <summary>Starts to listen for the turns to log.</summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void Attach()
    {
        CombatManager.Instance.CombatSetUp += combat =>
        {
            told.Clear();
            placed.Clear();
            reasons.Clear();
            Guard(() => LogRules(combat));
        };
        CombatManager.Instance.PlayerEndedTurn += (player, _) => Guard(() => OnPlayerEndedTurn(player));
        CombatManager.Instance.PlayerUnendedTurn += _ => pending = null;
        CombatManager.Instance.TurnStarted += combat => Guard(() => OnTurnStarted(combat));
        CombatManager.Instance.PlayerActionsDisabledChanged += combat => Guard(() => OnPlayerActionsChanged(combat));
        CombatManager.Instance.CombatEnded += room => Guard(() => OnCombatEnded(room));
    }

    /// <summary>
    ///     Forgets why the last card was refused, as the forecast starts to read another.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void ReadsCard()
    {
        changed = null;
        stop = null;
    }

    /// <summary>
    ///     Notes that a mod changes what <paramref name="method"/> does.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void FindsChange(MethodBase method)
    {
        changed = method;
    }

    /// <summary>
    ///     Notes that <paramref name="model"/> may do something in <paramref name="hook"/>, or that its code
    ///     can't be followed past <paramref name="stopped"/>.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void Acts(AbstractModel model, MethodInfo hook, (MethodBase In, object? At)? stopped)
    {
        reasons[model] = hook.Name + (stopped is null ? ", which does something" : PlaceOf(stopped));
    }

    /// <summary>
    ///     Returns words for where a trace gave up, or nothing when it didn't.
    /// </summary>
    private static string PlaceOf((MethodBase In, object? At)? stopped)
    {
        return stopped switch
        {
            null => string.Empty,
            (var place, MemberInfo met) => $", where {NameOf(place)} meets {NameOf(met)}",
            var (place, _) => $", where {NameOf(place)} can't be read",
        };

        static string NameOf(MemberInfo member)
        {
            return $"{member.DeclaringType?.Name}.{member.Name}";
        }
    }

    /// <summary>
    ///     Notes that the forecast can't read a card because of <paramref name="cause"/>, in
    ///     <paramref name="model"/> when it is the code of one.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void Stops(
        string cause,
        AbstractModel? model = null,
        (MethodBase In, object? At)? stopped = null
    )
    {
        if (model is not null)
            cause += $" of {model.Id}";

        if (model is not null && !LedgerListeners.IsFromGame(model))
            cause += $" from {GameplayMods.NameOf(model.GetType().Assembly)}";

        cause += PlaceOf(stopped);
        if (changed is not null)
        {
            cause
                += $", where {changed.DeclaringType?.Name}.{changed.Name} is patched by {string.Join(" and ", OtherMods.NamesOn(changed))}";
        }

        stop = cause;
    }

    /// <summary>
    ///     Logs why <paramref name="card"/> has no preview, after <paramref name="run"/> refused it or
    ///     when no forecast could start.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void Explain(CardModel card, ForecastRun? run)
    {
        if (run is null)
            Tell(card, "no ? asked for", WhyNotAsked(card));
        else if (run.Refused == Refusal.TooMuchWork)
            Tell(card, "? asked for", "the round has too many outcomes");
        else if (run.Refused is not null)
            Tell(card, "? asked for", stop ?? "what answers the card, or a death it causes");
    }

    /// <summary>
    ///     Logs that the <c>?</c> of <paramref name="card"/> couldn't be drawn, because of
    ///     <paramref name="cause"/>.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void MissesMark(CardModel card, string cause)
    {
        Tell(card, "? not drawn", cause);
    }

    /// <summary>
    ///     Logs where the question mark <paramref name="mark"/> of <paramref name="card"/> is on the
    ///     screen, once it has had time to be drawn, or that it is gone while the card is still hovered. It
    ///     does so once for each card in a fight.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void FollowsMark(CardModel card, Control mark)
    {
        if (!mark.IsInsideTree() || placed.Contains(card.Id))
            return;

        mark.GetTree().CreateTimer(0.2).Timeout += () => Guard(() =>
            {
                if (ForecastFeed.Previewed == card && placed.Add(card.Id))
                    Log.Info($"[VanillaPlusUI] The ? of {card.Id} is {PlaceOf(mark)}.");
            }
        );
    }

    private static string PlaceOf(Control mark)
    {
        if (!GodotObject.IsInstanceValid(mark) || !mark.IsInsideTree())
            return "gone 0.2 s after it was added";

        Transform2D place = mark.GetGlobalTransformWithCanvas();
        return $"visible {mark.IsVisibleInTree()}, at {place.Origin} of {mark.GetViewportRect().Size}, "
            + $"scale {place.Scale}, size {mark.Size}, colour {mark.Modulate} and {mark.SelfModulate}, z {mark.ZIndex}, "
            + $"child {mark.GetIndex()} of {mark.GetParent().GetChildCount()} in {mark.GetParent().Name}";
    }

    private static string WhyNotAsked(CardModel card)
    {
        if (card.Pile?.Type != PileType.Hand)
            return $"the card is in {card.Pile?.Type.ToString() ?? "no pile"}, not in the hand";

        if (!card.CanPlay(out UnplayableReason reason, out AbstractModel? preventer))
            return $"the game doesn't let you play it now ({reason}{(preventer is null ? "" : $", {preventer.Id}")})";

        return card.CanPlayTargeting(null) ? "the players' turn isn't under way" : "it isn't aimed at a target yet";
    }

    private static void Tell(CardModel card, string mark, string cause)
    {
        string line = $"[VanillaPlusUI] No preview of {card.Id}, {mark}: {cause}.";
        if (told.Add(line))
            Log.Info(line);
    }

    private static void Guard(Action handler)
    {
        // The game raises these events inside its turn loop, so nothing may escape a handler. A lost log
        // line doesn't switch the display off. No other build does this work, so it goes without a name.
        if (!ModEntry.Failsafe.Tripped)
            ModEntry.Failsafe.Attempt(handler, null);
    }

    private static void OnPlayerEndedTurn(Player player)
    {
        // The game readies a dead player as the turn starts, before the last round's result is logged.
        if (player.Creature is not
            {
                IsAlive: true,
                CombatState:
                { } combat,
            })
            return;

        pending = null;

        if (!ForecastDisplay.IsOn)
            return;

        // The game is partway through an action here, so this takes what the feed has and starts nothing.
        if (ForecastFeed.Last is not
            { } forecast)
        {
            Log.Warn($"[VanillaPlusUI] No forecast for round {combat.RoundNumber}.");
            return;
        }

        // In co-op, the last player to end their turn sets the forecast that counts. Until then the
        // others can still play cards, which can win the fight.
        List<Creature> creatures = combat.Creatures.ToList();
        if (CombatManager.Instance.AllPlayersReadyToEndTurn())
            pending = new PendingForecast(combat, combat.RoundNumber, forecast, creatures);

        Log.Info(
            $"[VanillaPlusUI] Forecast as round {combat.RoundNumber} ends (truncated {forecast.Truncated}):\n{Lines(creatures, c => $"{State(c)} -> {Describe(forecast, c)}")}"
        );

        List<string> notPreviewed = forecast
            .Creatures.Where(c => c.Value.NotPreviewed.Count > 0)
            .Select(c => $"#{c.Key.Value} {string.Join(", ", c.Value.NotPreviewed)}")
            .ToList();
        if (notPreviewed.Count > 0)
            Log.Info($"[VanillaPlusUI] Not previewed: {string.Join("; ", notPreviewed)}");

        HashSet<string> marking = [.. forecast.Creatures.SelectMany(c => c.Value.NotPreviewed)];
        foreach ((AbstractModel model, string reason) in reasons)
        {
            string line = $"[VanillaPlusUI] The ? of {model.Id} comes from {reason}.";
            if (marking.Contains(model.Id.ToString()) && told.Add(line))
                Log.Info(line);
        }
    }

    /// <summary>
    ///     Logs what other mods' rules of the run are set to, as the game saves it. It leaves out what is
    ///     long, which is a history, and what may name a player.
    /// </summary>
    private static void LogRules(CombatState combat)
    {
        foreach (ModifierModel rule in combat.RunState.Modifiers.Where(m => !LedgerListeners.IsFromGame(m)))
        {
            SavedProperties? saved = rule.ToSerializable().Props;
            IEnumerable<string> lists = (saved?.intArrays ?? [])
                .Select(p => $"{p.name} [{string.Join(", ", p.value)}]");
            IEnumerable<string> texts = (saved?.strings ?? [])
                .Where(p => p.value.Length is > 0 and <= 200 && !longNumber.IsMatch(p.value))
                .Select(p => $"{p.name} {p.value}");
            Log.Info($"[VanillaPlusUI] Rule {rule.Id}: {string.Join("; ", lists.Concat(texts))}.");
        }
    }

    private static void OnTurnStarted(CombatState combat)
    {
        if (combat.CurrentSide == CombatSide.Player)
            LogResult(combat, _ => true);
    }

    private static void OnPlayerActionsChanged(CombatState combat)
    {
        // The game raises this as a won fight ends, before it revives dead players and relics heal the living ones.
        if (!CombatManager.Instance.IsInProgress)
            LogResult(combat, _ => true);
    }

    private static void OnCombatEnded(CombatRoom room)
    {
        // Still pending here after a loss, or a win while the local player could act. After a win, revives and relics
        // such as Burning Blood have already changed the players' HP.
        LogResult(room.CombatState, c => c.Side == CombatSide.Enemy || c.IsDead);
    }

    private static void LogResult(ICombatState combat, Func<Creature, bool> comparable)
    {
        if (pending is not
            { } round)
            return;

        pending = null;

        if (!ReferenceEquals(round.Combat, combat))
        {
            Log.Info($"[VanillaPlusUI] Round {round.Number} has no result, because its fight was abandoned.");
            return;
        }

        List<Creature> creatures = round.Creatures.Where(comparable).ToList();
        List<Creature> skipped = round.Creatures.Except(creatures).ToList();
        List<Creature> joined = combat.Creatures.Except(round.Creatures).ToList();
        double chance = Chance(round.Forecast, creatures);
        string verdict = (chance > 0d, joined.Count + skipped.Count > 0) switch
        {
            (false, _) => "MISMATCH, no forecast outcome fits every creature",
            (true, true) =>
                $"PARTIAL, the compared creatures fit at {chance:0.##%} but others joined or weren't compared",
            (true, false) => $"MATCH at {chance:0.##%}",
        };
        string scope = CombatManager.Instance.IsInProgress ? "" : " (HP only, because the fight ended)";
        IEnumerable<string> lines =
        [
            Lines(creatures, c => Compare(round.Forecast, c)),
            Lines(skipped, c => $"forecast {Describe(round.Forecast, c)}, not compared because the fight ended"),
            Lines(joined, c => $"{State(c)}, joined, not forecast"),
        ];
        Log.Info(
            $"[VanillaPlusUI] Result of round {round.Number}: {verdict}{scope}\n{string.Join("\n", lines.Where(l => l.Length > 0))}"
        );
    }

    private static string Compare(ForecastResult forecast, Creature creature)
    {
        double chance = Chance(forecast, [creature]);
        return chance > 0d
            ? $"{State(creature)}, match at {chance:P0}"
            : $"{State(creature)}, MISMATCH, forecast {Describe(forecast, creature)}";
    }

    /// <summary>
    ///     Returns the chance the forecast gave all the creatures' present HP and block together, in one
    ///     outcome. A dead creature's block doesn't count, nor does any block once the fight has ended,
    ///     because the forecast runs on to the next turn, where block clears.
    /// </summary>
    private static double Chance(ForecastResult forecast, IReadOnlyList<Creature> creatures)
    {
        return forecast.Outcomes.Where(b => creatures.All(c => Fits(b.Ledger, c))).Sum(b => b.Probability);
    }

    private static bool Fits(Ledger ledger, Creature creature)
    {
        CreatureState state = ledger[CreatureMap.IdOf(creature)];
        bool blockCounts = creature.IsAlive && CombatManager.Instance.IsInProgress;
        return state.Hp == creature.CurrentHp && (!blockCounts || state.Block == creature.Block);
    }

    private static string Describe(ForecastResult forecast, Creature creature)
    {
        CreatureId id = CreatureMap.IdOf(creature);
        return string.Join(
            " or ",
            forecast
                .Outcomes.GroupBy(b => (b.Ledger[id].Hp, b.Ledger[id].Block))
                .Select(g => $"{g.Key.Hp} HP {g.Key.Block} block ({g.Sum(b => b.Probability):P0})")
        );
    }

    private static string State(Creature creature)
    {
        return $"{creature.CurrentHp} HP {creature.Block} block";
    }

    private static string Lines(IEnumerable<Creature> creatures, Func<Creature, string> describe)
    {
        return string.Join("\n", creatures.Select(c => $"  {c.Name} #{c.CombatId}: {describe(c)}"));
    }

    private sealed record PendingForecast
        (ICombatState Combat, int Number, ForecastResult Forecast, IReadOnlyList<Creature> Creatures);
}
