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
///     each round with its forecast, logs the ones that differ, and hands those that no <c>?</c> warned
///     of to <see cref="ModEntry.Reports"/>. Debug and play-test builds also log what changed the
///     creatures, and how many rounds were right, wrong, and without a forecast as the fight ends. They
///     log why a card has no preview, once in a fight for each reason.
/// </summary>
internal static class ForecastLog
{
    private const string HP = "HP";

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
    private static readonly List<(Creature Who, string What, int From, int To, string Cause)> changes = [];

    private static bool isAttached;
    private static PendingForecast? pending;

    /// <summary>
    ///     How many rounds of this fight were right, wrong, and without a forecast.
    /// </summary>
    private static (int Right, int Wrong, int Missing) rounds;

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
    ///     The patches that this fight has found to change each method, in words. The background thread
    ///     writes here and to <see cref="reasons"/> as well.
    /// </summary>
    private static readonly ConcurrentDictionary<MethodBase, ConcurrentDictionary<string, bool>> patches = new();

    /// <summary>
    ///     Everything in this fight that may put a <c>?</c> beside a number, by the name that the forecast
    ///     has for what it left out, and why it does.
    /// </summary>
    private static readonly ConcurrentDictionary<(string Source, string Reason), bool> reasons = new();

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
    ///     Logs and reports <paramref name="fault"/>, which a forecast of <paramref name="combat"/> goes on without,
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
        if (!faults.Add(string.Join('\n', text.Split('\n').Take(5))))
            return;

        Log.Warn($"[VanillaPlusUI] A forecast goes on without a part that failed: {text}");
        ModEntry.Reports.Tell(fault);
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
        CombatManager.Instance.TurnStarted += OnTurnStarted;
        CombatManager.Instance.PlayerActionsDisabledChanged += OnPlayerActionsChanged;
        CombatManager.Instance.CombatEnded += OnCombatEnded;
        Log.Info("[VanillaPlusUI] Logging every round that differs from its forecast.");
    }

    /// <summary>
    ///     Stops comparing, and drops the round in progress.
    /// </summary>
    public static void Detach()
    {
        isAttached = false;
        CombatManager.Instance.CombatSetUp -= OnSetUp;
        CombatManager.Instance.TurnEnded -= OnTurnEnded;
        CombatManager.Instance.TurnStarted -= OnTurnStarted;
        CombatManager.Instance.PlayerActionsDisabledChanged -= OnPlayerActionsChanged;
        CombatManager.Instance.CombatEnded -= OnCombatEnded;
        Drop();
    }

    /// <summary>
    ///     Receives the last forecast of the players' turn in <paramref name="combat"/>, once every player
    ///     has ended it and before any end-of-turn effect has run. <paramref name="forecast"/> is
    ///     <see langword="null"/> when there is none to compare the round with, and
    ///     <paramref name="missing"/> says why.
    /// </summary>
    public static void EndTurn(ICombatState combat, ForecastResult? forecast, string? missing)
    {
        if (isAttached)
            Guard(() => Follow(combat, forecast, missing));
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
        if (met is not null)
            patches.GetOrAdd(method, static _ => new ConcurrentDictionary<string, bool>())[met] = true;
    }

    /// <summary>
    ///     Notes that a mod changes what one of <paramref name="methods"/> does, as it did when somebody
    ///     asked before.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void RecallsChange(IEnumerable<MethodBase> methods)
    {
        changed = methods.FirstOrDefault(patches.ContainsKey);
        met = changed is null ? null : patches[changed].Keys.FirstOrDefault();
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
    ///     Notes that the forecast leaves out <paramref name="source"/>, because of the patches it found on
    ///     <paramref name="methods"/>.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void IsPatched(string source, IEnumerable<MethodBase> methods)
    {
        foreach (string patch in methods.SelectMany(m => patches.GetValueOrDefault(m)?.Keys ?? []))
            reasons[(source, patch)] = true;
    }

    /// <summary>
    ///     Notes that <paramref name="model"/> may do something in <paramref name="hook"/>, or that its code
    ///     can't be followed past <paramref name="stopped"/>.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    public static void Acts(AbstractModel model, MethodBase hook, (MethodBase In, object? At)? stopped)
    {
        string reason = hook.Name + (stopped is null ? ", which does something" : PlaceOf(stopped));
        reasons[(model.Id.ToString(), reason)] = true;
    }

    /// <summary>
    ///     Returns words for where a trace gave up, or nothing when it didn't.
    /// </summary>
    private static string PlaceOf((MethodBase In, object? At)? stopped)
    {
        return stopped switch
        {
            null => string.Empty,
            (var place, MemberInfo met) => $", where {PathOf(place)} meets {PathOf(met)}",
            var (place, _) => $", where {PathOf(place)} can't be read",
        };

        static string PathOf(MemberInfo member)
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

    private static void Follow(ICombatState combat, ForecastResult? forecast, string? missing)
    {
        Drop();

        if (!ForecastDisplay.IsOn)
            return;

        if (forecast is null)
        {
            rounds.Missing++;
            Log.Warn($"[VanillaPlusUI] No forecast for round {combat.RoundNumber}: {missing}.");
            return;
        }

        List<Creature> creatures = combat.Creatures.ToList();
        pending = new PendingForecast(combat, combat.RoundNumber, forecast, creatures, new MismatchReader(creatures));
        FollowChanges(creatures);

        Log.Debug(
            $"[VanillaPlusUI] Forecast as round {combat.RoundNumber} ends (truncated {forecast.Truncated}):\n{Lines(creatures, c => $"{State(LedgerReader.StateOf(c))} -> {Describe(forecast, c)}")}"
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
    ///     Logs each reason for a <c>?</c> in <paramref name="forecast"/>, once in a fight.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    private static void TellReasons(ForecastResult forecast)
    {
        HashSet<string> marking = [.. forecast.Creatures.SelectMany(c => c.Value.NotPreviewed)];
        foreach ((string source, string reason) in reasons.Keys.Where(r => marking.Contains(r.Source)))
        {
            string line = $"[VanillaPlusUI] The ? of {source} comes from {reason}.";
            if (told.Add(line))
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
        patches.Clear();
        reasons.Clear();
        rounds = default((int, int, int));
        Guard(() => LogRules(combat));
    }

    /// <summary>
    ///     Reads how the round ended once the players' next turn is up, when nothing of it has run. The
    ///     forecast ends here, unless <see cref="PlayerTurns.Costs"/> are still to come. An
    ///     extra turn whose player dies of them ends without a start, so that round is compared at the next end.
    /// </summary>
    private static void OnTurnEnded(CombatState combat)
    {
        if (pending?.End is not null)
            Guard(() => LogResult(combat, _ => true));

        if (combat.CurrentSide == CombatSide.Player && pending is not null)
        {
            Guard(() =>
                {
                    pending = pending with { End = new ForecastEnd(combat, true) };
                    if (pending.End.IsWhole)
                        LogResult(combat, _ => true);
                }
            );
        }
    }

    /// <summary>
    ///     Compares a round that waited for the last hits, which have landed by the time the players can
    ///     act.
    /// </summary>
    private static void OnTurnStarted(CombatState combat)
    {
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
            $"[VanillaPlusUI] Fight over: {rounds.Right} rounds right, {rounds.Wrong} wrong, {rounds.Missing} without a forecast."
        );
    }

    /// <summary>
    ///     Logs <paramref name="report"/>. If the box is ticked now and no <c>?</c> warned of the wrong
    ///     round, it also sends it. The first report of a session needs longer than a frame to write, so
    ///     this runs on a background thread.
    /// </summary>
    private static void Write(MismatchReport report)
    {
        ReportSender? sender = ModEntry.Reports.IsOn && report.HasUnmarkedMismatch ? ModEntry.Reports.Sender : null;
        _ = Task.Run(() => ModEntry.Failsafe.Attempt(
                () =>
                {
                    string json = report.ToJson();
                    Log.Info($"[VanillaPlusUI] Mismatch report: {json}");
                    _ = sender?.SendMismatch(json);
                },
                null
            )
        );
    }

    /// <summary>
    ///     Compares the round with its forecast, and logs the result. A creature that isn't
    ///     <paramref name="comparable"/> has changed since the round stopped, which only matters when the
    ///     round stopped before its end.
    /// </summary>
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

        ForecastEnd end = round.End ?? new ForecastEnd(combat, false);
        if (round.End is not null)
            comparable = end.Knows;

        List<Creature> creatures = round.Creatures.Where(comparable).ToList();
        List<Creature> skipped = round.Creatures.Except(creatures).ToList();
        List<Creature> joined = end.Creatures.Except(round.Creatures).ToList();
        List<CreatureState> states = creatures.Select(c => end[c]).ToList();
        double chance = Chance(round.Forecast, states);
        bool hasEnded = !CombatManager.Instance.IsInProgress;
        double hpChance = chance > 0d || !hasEnded ? 0d : Chance(round.Forecast, states, false);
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
            Lines(creatures, c => Compare(round.Forecast, c, end[c])),
            Lines(skipped, c => $"forecast {Describe(round.Forecast, c)}, not compared because {(hasEnded ? "the fight ended" : "its turn started another way")}"),
            Lines(joined, c => $"{State(end[c])}, joined, not forecast"),
        ];
        Log.LogMessage(
            chance > 0d ? LogLevel.Debug : LogLevel.Info,
            LogType.Generic,
            $"[VanillaPlusUI] Result of round {round.Number}: {verdict}{scope}\n{string.Join("\n", lines.Where(l => l.Length > 0))}"
        );
        if (chance > 0d)
        {
            rounds.Right++;
            LogRight(round, creatures, end);
            return;
        }

        rounds.Wrong++;
        List<string> causes = changes
            .Where(c => creatures.Contains(c.Who) && Chance(round.Forecast, [end[c.Who]]) == 0d)
            .Select(c => $"  #{c.Who.CombatId} {c.What} {c.From} -> {c.To} by {c.Cause}")
            .ToList();
        if (causes.Count > 0)
            Log.Info($"[VanillaPlusUI] What changed the creatures that don't fit:\n{string.Join("\n", causes)}");

        Write(
            round.AtTurnEnd.Read(
                round,
                end,
                onlyHpFits ? MismatchVerdict.BlockMismatch : MismatchVerdict.Mismatch,
                c => comparable(c) ? Chance(round.Forecast, [end[c]]) > 0d : null
            )
        );
    }

    /// <summary>
    ///     Logs what happened to the HP of <paramref name="creatures"/> in a <paramref name="round"/> that
    ///     came out right, so that a play test shows what was tried. An HP the same at both ends can hide a
    ///     heal.
    /// </summary>
    [Conditional("DEBUG")]
    [Conditional("UAT")]
    private static void LogRight(PendingForecast round, IReadOnlyList<Creature> creatures, ForecastEnd end)
    {
        Log.Info($"[VanillaPlusUI] Round {round.Number} was right: {string.Join("; ", creatures.Select(Summary))}.");

        string Summary(Creature creature)
        {
            string steps = string.Concat(
                changes.Where(c => c.Who == creature && c.What == HP).Select(c => $"{c.To - c.From:+0;-0} ")
            );
            string mark = IsMarked(round.Forecast, creature) ? " with a ?" : "";
            return $"{NameOf(creature)} #{creature.CombatId} {steps}to {State(end[creature])}{mark}";
        }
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
            Action<int, int> onHp = (from, to) => Note(creature, HP, from, to);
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
            Guard(() => changes.Add((creature, what, from, to, CauseNow())));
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

    private static string Compare(ForecastResult forecast, Creature creature, CreatureState end)
    {
        double chance = Chance(forecast, [end]);
        return chance > 0d
            ? $"{State(end)}, match at {chance:P0}"
            : $"{State(end)}, MISMATCH{(IsMarked(forecast, creature) ? " beside a ?" : "")}, forecast {Describe(forecast, creature)}";
    }

    private static bool IsMarked(ForecastResult forecast, Creature creature)
    {
        return forecast.For(CreatureMap.IdOf(creature)).NotPreviewed.Count > 0;
    }

    /// <summary>
    ///     Returns the chance the forecast gave the HP of all <paramref name="ends"/> together in one
    ///     outcome, and their block when <paramref name="withBlock"/> is set. A dead creature's block
    ///     doesn't count.
    /// </summary>
    private static double Chance(ForecastResult forecast, IReadOnlyList<CreatureState> ends, bool withBlock = true)
    {
        return forecast.Outcomes.Where(b => ends.All(e => Fits(b.Ledger[e.Id], e))).Sum(b => b.Probability);

        bool Fits(CreatureState state, CreatureState end)
        {
            return state.Hp == end.Hp && (!withBlock || !end.IsAlive || state.Block == end.Block);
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

    private static string State(CreatureState creature)
    {
        return $"{creature.Hp} HP {creature.Block} block";
    }

    private static string Lines(IEnumerable<Creature> creatures, Func<Creature, string> describe)
    {
        return string.Join("\n", creatures.Select(c => $"  {NameOf(c)} #{c.CombatId}: {describe(c)}"));
    }

    /// <summary>
    ///     Returns the name of <paramref name="creature"/>, or of their character for a player. The game
    ///     names a player in co-op by their account, which has no place in a log that people share.
    /// </summary>
    private static string NameOf(Creature creature)
    {
        return creature.Player?.Character.Title.GetFormattedText() ?? creature.Name;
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
    )
    {
        /// <summary>
        ///     How everyone is as the round ends, or <see langword="null"/> while it goes on.
        /// </summary>
        public ForecastEnd? End { get; init; }
    }
}
