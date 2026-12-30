using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using Godot;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Reports;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Logs what goes wrong inside a forecast. Once <see cref="Attach"/> has run, it also compares
///     each round with its forecast, logs the ones that differ and the count of each fight, and hands
///     both to <see cref="ModEntry.Reports"/>. Debug and play-test builds also log what changed the
///     creatures, and how many rounds were right, wrong, and without a forecast as the fight ends. They
///     log why a card has no preview, once in a fight for each reason.
/// </summary>
internal static class ForecastLog
{
    /// <summary>
    ///     The last method that this thread found a mod to change.
    /// </summary>
    [ThreadStatic]
    private static MethodBase? changed;

    /// <summary>
    ///     The patch that this thread last found to change something, in words.
    /// </summary>
    [ThreadStatic]
    private static string? met;

    /// <summary>
    ///     The faults that this fight has logged, each by its message and the places it came through last.
    /// </summary>
    private static readonly HashSet<string> faults = [];

    private static readonly WeakReference<ICombatState?> faulty = new(null);

    /// <summary>
    ///     What has changed each creature since the forecast that is <see cref="pending"/>, in order.
    /// </summary>
    private static readonly List<(Creature Who, string What)> changes = [];

    private static bool isAttached;
    private static PendingForecast? pending;

    /// <summary>
    ///     How many rounds of this fight had no forecast.
    /// </summary>
    private static int missing;

    /// <summary>
    ///     How the rounds of this fight that had a forecast came out.
    /// </summary>
    private static FightCount count = new();

    /// <summary>
    ///     Stops following the creatures for <see cref="changes"/>.
    /// </summary>
    private static Action? unfollow;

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

    /// <summary>
    ///     How many exceptions the forecasts have contained.
    /// </summary>
    public static int Faults { get; private set; }

    /// <summary>
    ///     Logs <paramref name="fault"/>, which a forecast of <paramref name="combat"/> goes on without,
    ///     with its stack, once in a fight.
    /// </summary>
    public static void Contain(Exception fault, ICombatState combat)
    {
        Faults++;

        if (!faulty.TryGetTarget(out ICombatState? last) || last != combat)
        {
            faults.Clear();
            faulty.SetTarget(combat);
        }

        string text = fault.ToString();
        if (faults.Add(string.Join('\n', text.Split('\n').Take(5))))
            Log.Warn($"[VanillaPlusUI] A forecast goes on without a part that failed: {text}");
    }

    /// <summary>
    ///     Starts to compare each round with its forecast, unless it already does.
    /// </summary>
    public static void Attach()
    {
        if (isAttached)
            return;

        isAttached = true;
        CombatManager.Instance.CombatSetUp += OnSetUp;
        CombatManager.Instance.TurnEnded += OnTurnEnded;
        CombatManager.Instance.PlayerActionsDisabledChanged += OnPlayerActionsChanged;
        CombatManager.Instance.CombatEnded += OnCombatEnded;
        Log.Info("[VanillaPlusUI] Logging every round that differs from its forecast.");
    }

    /// <summary>
    ///     Stops comparing, and drops the round in progress and the count of the fight.
    /// </summary>
    public static void Detach()
    {
        isAttached = false;
        CombatManager.Instance.CombatSetUp -= OnSetUp;
        CombatManager.Instance.TurnEnded -= OnTurnEnded;
        CombatManager.Instance.PlayerActionsDisabledChanged -= OnPlayerActionsChanged;
        CombatManager.Instance.CombatEnded -= OnCombatEnded;
        Drop();
        StartCount();
    }

    /// <summary>
    ///     Receives the last forecast of the players' turn in <paramref name="combat"/>, once every player
    ///     has ended it and before any end-of-turn effect has run. <paramref name="forecast"/> is
    ///     <see langword="null"/> when there is none to compare the round with.
    /// </summary>
    public static void EndTurn(ICombatState combat, ForecastResult? forecast)
    {
        if (isAttached)
            Guard(() => Follow(combat, forecast));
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
    ///     Notes that <paramref name="patch"/> may change what <paramref name="method"/> does. A mod that
    ///     rewrites the method has no patch to name.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void Meets(MethodInfo? patch, MethodBase method)
    {
        string on = $"{method.DeclaringType?.Name}.{method.Name}";
        met = patch is null ? $"a rewritten {on}" : $"{patch.DeclaringType?.Name}.{patch.Name} on {on}";
    }

    /// <summary>
    ///     Notes that the patch this thread met last may change what <paramref name="model"/> does.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void IsPatched(AbstractModel model)
    {
        reasons[model] = $"{met}";
    }

    /// <summary>
    ///     Notes that <paramref name="model"/> may do something in <paramref name="hook"/>, or that its code
    ///     can't be followed past <paramref name="stopped"/>.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void Acts(AbstractModel model, MethodBase hook, (MethodBase In, object? At)? stopped)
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
            string kinds = member is MethodInfo { IsGenericMethod: true } made
                ? $"<{string.Join(", ", made.GetGenericArguments().Select(t => t.Name))}>"
                : string.Empty;
            return $"{member.DeclaringType?.Name}.{member.Name}{kinds}";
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
                += $", where {changed.DeclaringType?.Name}.{changed.Name} is patched by {string.Join(" and ", OtherMods.NamesOn(changed))}, and meets {met}";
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
        // line doesn't switch the display off. Only a build that compares rounds does this work, so this
        // passes no name to Attempt.
        if (!ModEntry.Failsafe.Tripped)
            ModEntry.Failsafe.Attempt(handler, null);
        else
            Drop();
    }

    private static void Drop()
    {
        pending = null;
        unfollow?.Invoke();
        unfollow = null;
    }

    private static void StartCount()
    {
        count = new FightCount();
        missing = 0;
    }

    private static void Follow(ICombatState combat, ForecastResult? forecast)
    {
        Drop();

        if (!ForecastDisplay.IsOn)
            return;

        if (forecast is null)
        {
            missing++;
            Log.Warn($"[VanillaPlusUI] No forecast for round {combat.RoundNumber}.");
            return;
        }

        List<Creature> creatures = combat.Creatures.ToList();
        pending = new PendingForecast(combat, combat.RoundNumber, forecast, creatures, new MismatchReader(creatures));
        FollowChanges(creatures);

        Log.Debug(
            $"[VanillaPlusUI] Forecast as round {combat.RoundNumber} ends (truncated {forecast.Truncated}):\n{Lines(creatures, c => $"{State(c)} -> {Describe(forecast, c)}")}"
        );

        List<string> notPreviewed = forecast
            .Creatures.Where(c => c.Value.NotPreviewed.Count > 0)
            .Select(c => $"#{c.Key.Value} {string.Join(", ", c.Value.NotPreviewed)}")
            .ToList();
        if (notPreviewed.Count > 0)
            Log.Debug($"[VanillaPlusUI] Not previewed: {string.Join("; ", notPreviewed)}");

        TellReasons(forecast);
    }

    /// <summary>
    ///     Logs why each rule or relic of another mod puts a <c>?</c> in <paramref name="forecast"/>, once
    ///     in a fight.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    private static void TellReasons(ForecastResult forecast)
    {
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
    [Conditional("DEBUG")]
    [Conditional("UAT")]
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

    private static void OnSetUp(CombatState combat)
    {
        told.Clear();
        placed.Clear();
        reasons.Clear();
        StartCount();
        Guard(() => LogRules(combat));
    }

    private static void OnTurnEnded(CombatState combat)
    {
        // The players' next turn is up, and nothing of it has run. The forecast ends here.
        if (combat.CurrentSide == CombatSide.Player)
            Guard(() => LogResult(combat, _ => true));
    }

    private static void OnPlayerActionsChanged(CombatState combat)
    {
        // The game raises this as a won fight ends, before it revives dead players and relics heal the living ones.
        if (!CombatManager.Instance.IsInProgress)
            Guard(() => LogResult(combat, _ => true));
    }

    private static void OnCombatEnded(CombatRoom room)
    {
        // Still pending here after a loss, or a win while the local player could act. After a win, revives and relics
        // such as Burning Blood have already changed the players' HP. A loss stops the round partway, so the enemies
        // haven't had the rest of it.
        Guard(() =>
            {
                bool isLost = room.CombatState.Players.All(p => p.Creature.IsDead);
                LogResult(room.CombatState, c => c.IsDead || (c.Side == CombatSide.Enemy && !isLost));
            }
        );
        LogCount();
        Guard(SendCount);
    }

    /// <summary>
    ///     Logs how many rounds of the fight were right, wrong, and without a forecast. A play-test with
    ///     no wrong round then still shows that the comparison ran.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    private static void LogCount()
    {
        Log.Info(
            $"[VanillaPlusUI] Fight over: {count.Rounds - count.WrongRounds} rounds right, {count.WrongRounds} wrong, {missing} without a forecast."
        );
    }

    /// <summary>
    ///     Logs the count of the fight and hands it over, unless no round was compared.
    /// </summary>
    private static void SendCount()
    {
        FightCount done = count with
        {
            ModVersion = MismatchReader.ModVersion, GameVersion = ModHelper.GetGameVersion(),
        };
        StartCount();
        if (done.Rounds > 0)
            Write("Fight count", done.ToJson, (sender, json) => sender.SendCount(json));
    }

    /// <summary>
    ///     Logs <paramref name="title"/> and the JSON that <paramref name="toJson"/> returns, and hands
    ///     the JSON to <paramref name="send"/> if the box is ticked now. The first report of a session
    ///     needs longer than a frame to write, so this runs on a background thread.
    /// </summary>
    private static void Write(string title, Func<string> toJson, Action<ReportSender, string> send)
    {
        ReportSender? sender = ModEntry.Reports.IsOn ? ModEntry.Reports.Sender : null;
        _ = Task.Run(() => ModEntry.Failsafe.Attempt(
                () =>
                {
                    string json = toJson();
                    Log.Info($"[VanillaPlusUI] {title}: {json}");
                    if (sender is not null)
                        send(sender, json);
                },
                null
            )
        );
    }

    private static void LogResult(ICombatState combat, Func<Creature, bool> comparable)
    {
        if (pending is not
            { } round)
            return;

        Drop();

        // The game kills every player of a run that is abandoned.
        if (!ReferenceEquals(round.Combat, combat) || RunManager.Instance.IsAbandoned)
        {
            Log.Info($"[VanillaPlusUI] Round {round.Number} has no result, because its fight was abandoned.");
            return;
        }

        List<Creature> creatures = round.Creatures.Where(comparable).ToList();
        List<Creature> skipped = round.Creatures.Except(creatures).ToList();
        List<Creature> joined = combat.Creatures.Except(round.Creatures).ToList();
        double chance = Chance(round.Forecast, creatures);
        bool hasEnded = !CombatManager.Instance.IsInProgress;
        double hpChance = chance > 0d || !hasEnded ? 0d : Chance(round.Forecast, creatures, false);
        bool onlyHpFits = hpChance > 0d;
        string verdict = (chance > 0d, joined.Count + skipped.Count > 0) switch
        {
            (false, _) when onlyHpFits => $"BLOCK MISMATCH, only the HP fits, at {hpChance:0.##%}",
            (false, _) => "MISMATCH, no forecast outcome fits every creature",
            (true, true) =>
                $"PARTIAL, the compared creatures fit at {chance:0.##%} but others joined or weren't compared",
            (true, false) => $"MATCH at {chance:0.##%}",
        };
        string scope = hasEnded ? " (the fight ended)" : "";
        if (chance == 0d && round.Forecast.Truncated)
            scope += " (the forecast left out unlikely outcomes)";

        IEnumerable<string> lines =
        [
            Lines(creatures, c => Compare(round.Forecast, c)),
            Lines(skipped, c => $"forecast {Describe(round.Forecast, c)}, not compared because the fight ended"),
            Lines(joined, c => $"{State(c)}, joined, not forecast"),
        ];
        Log.LogMessage(
            chance > 0d ? LogLevel.Debug : LogLevel.Info,
            LogType.Generic,
            $"[VanillaPlusUI] Result of round {round.Number}: {verdict}{scope}\n{string.Join("\n", lines.Where(l => l.Length > 0))}"
        );
        count = count.With(chance > 0d, round.Forecast.Creatures.Values.SelectMany(c => c.NotPreviewed));
        if (chance > 0d)
            return;

        List<string> causes = changes
            .Where(c => creatures.Contains(c.Who) && Chance(round.Forecast, [c.Who]) == 0d)
            .Select(c => $"  #{c.Who.CombatId} {c.What}")
            .ToList();
        if (causes.Count > 0)
            Log.Info($"[VanillaPlusUI] What changed the creatures that don't fit:\n{string.Join("\n", causes)}");

        MismatchReport report = round.AtTurnEnd.Read(
            round,
            onlyHpFits ? MismatchVerdict.BlockMismatch : MismatchVerdict.Mismatch,
            c => comparable(c) ? Chance(round.Forecast, [c]) > 0d : null
        );
        Write(
            "Mismatch report",
            report.ToJson,
            (sender, json) => sender.SendMismatch(json, report.HasUnmarkedMismatch)
        );
    }

    /// <summary>
    ///     Notes each change to the HP and the block of <paramref name="creatures"/> until the round has
    ///     its result, with the code behind it. To capture the stack for this costs too much for a released
    ///     build.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    private static void FollowChanges(IReadOnlyList<Creature> creatures)
    {
        changes.Clear();
        Action? undo = null;

        foreach (Creature creature in creatures)
        {
            Action<int, int> onHp = (from, to) => Note(creature, "HP", from, to);
            Action<int, int> onBlock = (from, to) => Note(creature, "block", from, to);
            creature.CurrentHpChanged += onHp;
            creature.BlockChanged += onBlock;
            undo += () =>
            {
                creature.CurrentHpChanged -= onHp;
                creature.BlockChanged -= onBlock;
            };
        }

        unfollow = undo;

        static void Note(Creature creature, string what, int from, int to)
        {
            Guard(() => changes.Add((creature, $"{what} {from} -> {to} by {CauseNow()}")));
        }
    }

    /// <summary>
    ///     Returns the models and the mods whose code is running, the nearest first, or the game's own
    ///     method when there are none.
    /// </summary>
    private static string CauseNow()
    {
        List<string> running = new StackTrace(false)
            .GetFrames()
            .Select(f => f.GetMethod()?.DeclaringType)
            .OfType<Type>()
            .Where(t => IsModel(t) || GameplayMods.ChangesGameplay(t))
            // The code of an async method is in a class of its own, named after the method.
            .Select(t => $"{t.DeclaringType?.Name}{(t.DeclaringType is null ? "" : ".")}{t.Name}")
            .Distinct()
            .Take(4)
            .ToList();
        return running.Count > 0 ? string.Join(" < ", running) : "the game";

        static bool IsModel(Type type)
        {
            for (Type? outer = type; outer is not null; outer = outer.DeclaringType)
            {
                if (outer.IsAssignableTo(typeof(AbstractModel)))
                    return true;
            }

            return false;
        }
    }

    private static string Compare(ForecastResult forecast, Creature creature)
    {
        double chance = Chance(forecast, [creature]);
        bool isMarked = forecast.For(CreatureMap.IdOf(creature)).NotPreviewed.Count > 0;
        return chance > 0d
            ? $"{State(creature)}, match at {chance:P0}"
            : $"{State(creature)}, MISMATCH{(isMarked ? " beside a ?" : "")}, forecast {Describe(forecast, creature)}";
    }

    /// <summary>
    ///     Returns the chance the forecast gave all the creatures' present HP together in one outcome, and
    ///     their block when <paramref name="withBlock"/> is set. A dead creature's block doesn't count.
    /// </summary>
    private static double Chance(ForecastResult forecast, IReadOnlyList<Creature> creatures, bool withBlock = true)
    {
        return forecast.Outcomes.Where(b => creatures.All(c => Fits(b.Ledger, c))).Sum(b => b.Probability);

        bool Fits(Ledger ledger, Creature creature)
        {
            CreatureState state = ledger[CreatureMap.IdOf(creature)];
            return state.Hp == creature.CurrentHp
                && (!withBlock || creature.IsDead || state.Block == creature.Block);
        }
    }

    private static string Describe(ForecastResult forecast, Creature creature)
    {
        CreatureId id = CreatureMap.IdOf(creature);
        return string.Join(
            " or ",
            ReportedOutcome.All(forecast, id).Select(o => $"{o.Hp} HP {o.Block} block ({o.Chance:P0})")
        );
    }

    private static string State(Creature creature)
    {
        return $"{creature.CurrentHp} HP {creature.Block} block";
    }

    private static string Lines(IEnumerable<Creature> creatures, Func<Creature, string> describe)
    {
        return string.Join("\n", creatures.Select(c => $"  {NameOf(c)} #{c.CombatId}: {describe(c)}"));

        // The game names a player in co-op by their account, which has no place in a log that people share.
        static string NameOf(Creature creature)
        {
            return creature.Player?.Character.Title.GetFormattedText() ?? creature.Name;
        }
    }

    /// <summary>A round that is under way.</summary>
    /// <param name="Combat">The fight it is in.</param>
    /// <param name="Number">The number of the round.</param>
    /// <param name="Forecast">What it is compared with.</param>
    /// <param name="Creatures">
    ///     Everyone in the fight as the players' turn ended.
    /// </param>
    /// <param name="AtTurnEnd">How they were at that moment.</param>
    internal sealed record PendingForecast
    (
        ICombatState Combat,
        int Number,
        ForecastResult Forecast,
        IReadOnlyList<Creature> Creatures,
        MismatchReader AtTurnEnd
    );
}
