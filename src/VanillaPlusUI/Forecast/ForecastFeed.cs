using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Decides when to forecast. The game raises one event a frame at most when the combat state
///     changes, which starts a new forecast and drops the one in progress. A hovered card starts one
///     more, of the round after that card. The forecast then takes a slice of each frame until it is
///     done, and the display keeps the last finished one until then. The search for the Block that
///     would save a player who dies in it comes last. The feed waits while the game runs cards and
///     other effects, and forecasts what they left behind. Once the players' turn has ended,
///     <see cref="RoundFollower"/> takes over until they can act again. It also waits while the code
///     of something new in the fight, or of a rule of the run, is read in the background. It never
///     holds a frame for it. Between forecasts this listens to nothing that runs every frame.
/// </summary>
internal static class ForecastFeed
{
    /// <summary>
    ///     How often a forecast may wait for answers before it finds the rest itself.
    /// </summary>
    private const int MOST_WAITS = 8;

    /// <summary>
    ///     How long the last forecast of a turn may take as the turn ends, because no frame comes after
    ///     it.
    /// </summary>
    private static readonly TimeSpan lastSlice = TimeSpan.FromMilliseconds(0.5);

    private static readonly TimeSpan slice = TimeSpan.FromMilliseconds(0.25);

    /// <summary>
    ///     The forecast in progress of the round after the hovered card.
    /// </summary>
    private static ForecastRun? afterCard;

    private static bool listening;
    private static (CardModel Card, Creature? Target)? preview;

    /// <summary>
    ///     The rehearsal in progress before a fight's first turn.
    /// </summary>
    private static Rehearsal? rehearsal;

    /// <summary>
    ///     The finished forecasts of the cards hovered since the combat last changed.
    /// </summary>
    private static readonly Dictionary<(CardModel Card, Creature? Target), ForecastRun> previews = new();

    /// <summary>
    ///     How often the forecast in progress has had to wait for answers.
    /// </summary>
    private static int waits;

    /// <summary>
    ///     The forecast of the round as it stands, which no card has a part in. It stays here once it is
    ///     done, until the combat changes.
    /// </summary>
    private static ForecastRun? round;

    /// <summary>
    ///     The search in progress for the Block that saves whoever dies in the forecast on show.
    /// </summary>
    private static BlockToLive? search;

    /// <summary>
    ///     The forecast in progress that <see cref="search"/> has asked for.
    /// </summary>
    private static ForecastRun? trial;

    /// <summary>
    ///     The last finished forecast of the round as it stands, without a card, or <see langword="null"/>
    ///     once the combat has changed since.
    /// </summary>
    public static ForecastResult? Last => round?.Result;

    private static IReadOnlyList<Player> Players => RunManager.Instance.DebugOnlyGetState()?.Players ?? [];

    /// <summary>
    ///     The card whose preview was last asked for, or <see langword="null"/> when none is.
    /// </summary>
    public static CardModel? Previewed => preview?.Card;

    /// <summary>
    ///     Starts to listen for changes to the fight.
    /// </summary>
    public static void Attach()
    {
        CombatManager.Instance.StateTracker.CombatStateChanged += OnStateChanged;
        CombatManager.Instance.CombatSetUp += OnSetUp;
        CombatManager.Instance.CombatEnded += OnEnded;
        CombatManager.Instance.PlayerEndedTurn += OnReady;
        CombatManager.Instance.PlayerUnendedTurn += OnReady;
    }

    /// <summary>
    ///     Stops listening and drops every forecast.
    /// </summary>
    public static void Detach()
    {
        CombatManager.Instance.StateTracker.CombatStateChanged -= OnStateChanged;
        CombatManager.Instance.CombatSetUp -= OnSetUp;
        CombatManager.Instance.CombatEnded -= OnEnded;
        CombatManager.Instance.PlayerEndedTurn -= OnReady;
        CombatManager.Instance.PlayerUnendedTurn -= OnReady;
        RoundFollower.Stop();
        round = null;
        previews.Clear();
        StopWork();
    }

    /// <summary>
    ///     Shows the round as if <paramref name="card"/> had been played on <paramref name="target"/>,
    ///     until <see cref="EndPreview"/> or until the card leaves the hand. A new card or target drops
    ///     the preview in progress.
    /// </summary>
    public static void Preview(CardModel card, Creature? target)
    {
        if (preview == (card, target))
            return;

        preview = (card, target);
        waits = 0;
        Work();
    }

    /// <summary>Goes back to the round without a card.</summary>
    public static void EndPreview()
    {
        if (preview is null)
            return;

        preview = null;
        Work();
    }

    /// <summary>
    ///     Drops every forecast and starts another on the next frame.
    /// </summary>
    public static void Restart()
    {
        round = null;
        previews.Clear();
        waits = 0;
        KnownAnswers.EndMoment();
        rehearsal?.StartAgain();
        Work();
    }

    /// <summary>
    ///     Hands over the forecast of the round as the players' turn ends, before anything of its end has
    ///     run. Returns <see langword="null"/> when what the players did last isn't in one, and the little
    ///     time there is isn't enough for another. <paramref name="missing"/> then says what stood in the
    ///     way, unless the forecast is off.
    /// </summary>
    public static ForecastResult? EndTurn(out string? missing)
    {
        long began = Stopwatch.GetTimestamp();
        StopWork();
        previews.Clear();

        // The game tells of a change a frame late.
        if (Traverse
                .Create(CombatManager.Instance.StateTracker)
                .Field<Task?>("_combatStateChangedDeferredTask")
                .Value is
            {
                IsCompleted: false,
            })
        {
            round = null;
            KnownAnswers.EndMoment();
        }

        missing = ForecastDisplay.IsOn ? FinishLast(began) : null;
        ForecastResult? last = Last;
        round = null;
        return last;
    }

    /// <summary>
    ///     Finishes the last forecast of a turn in what is left of its time since
    ///     <paramref name="began"/>, and returns why it has no result, or <see langword="null"/> when it
    ///     has one.
    /// </summary>
    private static string? FinishLast(long began)
    {
        if (round?.IsDone != true)
        {
            if (!ModelReader.KnowsFight())
                return "the code of something new in the fight is still being read";

            if (KnownAnswers.AreComing())
                return "the background work on the fight isn't done";

            if (!KnownAnswers.TryWith(() => WorkOn(ref round, () => ForecastService.Start(), false, lastSlice, began)))
            {
                round = null;
                return "the fight raised a question that needs background work";
            }
        }

        return round switch
        {
            null => "it couldn't start",
            { IsDone: false } => $"{Stopwatch.GetElapsedTime(began).TotalMilliseconds:0.0} ms wasn't enough",
            { Result: null } => "the round has too many outcomes",
            _ => null,
        };
    }

    /// <summary>
    ///     Works on <paramref name="run"/>, which <paramref name="start"/> gives when there is none, for
    ///     what is left of <paramref name="budget"/> since <paramref name="began"/>. Returns whether there
    ///     is nothing left to do. A forecast that throws costs only itself, whether it is
    ///     <paramref name="ofCard"/> or of the round.
    /// </summary>
    private static bool WorkOn(
        ref ForecastRun? run,
        Func<ForecastRun?> start,
        bool ofCard,
        TimeSpan budget,
        long began
    )
    {
        try
        {
            run ??= start();
            return run is null || ForecastService.Advance(run, budget - Stopwatch.GetElapsedTime(began));
        }
        catch (Exception ex)
        {
            run = ForecastService.StandIn(ex, ofCard);
            return true;
        }
    }

    private static void Work()
    {
        DropWork();
        if (listening)
            return;

        listening = true;
        ((SceneTree)Engine.GetMainLoop()).ProcessFrame += Tick;
    }

    // The game raises these inside its own set-up and turn loop, so nothing may escape them.
    private static void OnStateChanged(CombatState combat)
    {
        KnownAnswers.EndMoment();
        ModEntry.Failsafe.Run(RoundFollower.IsFollowing ? RoundFollower.ShowChange : Restart);
    }

    private static void OnReady(Player player, bool canBackOut)
    {
        OnReady(player);
    }

    private static void OnReady(Player player)
    {
        ModEntry.Failsafe.Run(ForecastDisplay.RefreshAll);
    }

    private static void OnSetUp(CombatState combat)
    {
        ModEntry.Failsafe.Run(() =>
            {
                // The game can leave a fight during the enemies' turn.
                RoundFollower.Stop();
                OtherMods.LookAgain(combat);
                rehearsal = new Rehearsal();
                Restart();
            }
        );
    }

    private static void OnEnded(CombatRoom room)
    {
        preview = null;
        ModEntry.Failsafe.Run(() =>
            {
                // A lost fight ends during the enemies' turn.
                RoundFollower.Stop();
                Restart();
            }
        );
    }

    private static void Tick()
    {
        ModEntry.Failsafe.Run(OnFrame);
    }

    private static void OnFrame()
    {
        long began = Stopwatch.GetTimestamp();

        // Once a player can act, a rehearsal would be the hitch it is there to prevent.
        if (!ForecastDisplay.IsOn || PlayersCanAct())
            rehearsal = null;

        if (rehearsal is not null)
        {
            if (!KnownAnswers.AreComing() && ModelReader.KnowsFight() && !Rehearse(rehearsal))
                rehearsal = null;

            return;
        }

        if (RoundFollower.IsFollowing)
        {
            StopWork();
            RoundFollower.Show();
            return;
        }

        if (!ForecastDisplay.IsOn || !PlayersCanAct())
        {
            round = null;
            Finish(null);
            return;
        }

        ForecastRun? run = round?.IsDone == true ? afterCard : round;
        if (EffectsAreRunning() || KnownAnswers.AreComing() || (round is null && !ModelReader.KnowsFight()))
            return;

        if (search is not null)
        {
            LookForBlock(search, began);
            return;
        }

        if (round?.IsDone != true)
        {
            if (!TryFinish(ref round, () => ForecastService.Start(), false, began))
                return;

            // A preview takes its first slice on the next frame, and the display waits for it.
            if (Last is not null && preview is not null)
                return;
        }

        if (preview is
            {
                // Once the card is played, the fight already holds what it did.
                Card.Pile.Type: PileType.Hand,
            } hovered)
        {
            if (!TryFinish(
                    ref afterCard,
                    () => previews.GetValueOrDefault(hovered)
                        ?? ForecastService.StartPreview(hovered.Card, hovered.Target),
                    true,
                    began
                ))
                return;

            // A preview that was here already has had its line in the log.
            if (afterCard is null || previews.TryAdd(hovered, afterCard))
                ForecastLog.Explain(hovered.Card, afterCard);

            Finish(hovered.Card.Id.ToString());
            return;
        }

        if (preview is
            { } gone)
            ForecastLog.Explain(gone.Card, null);

        Finish(null);
    }

    /// <summary>
    ///     Works on a run for what is left of the slice since <paramref name="began"/>, and returns
    ///     whether there is nothing left to do. A start can use up the slice by itself, and the run then
    ///     only takes its smallest step.
    /// </summary>
    private static bool TryFinish(ref ForecastRun? forecast, Func<ForecastRun?> start, bool ofCard, long began)
    {
        ForecastRun? worked = forecast;
        bool isDone = false;

        // Something that never stays the same would keep the forecast waiting for good.
        if (waits >= MOST_WAITS)
            Step();
        else if (!KnownAnswers.TryWith(Step))
        {
            waits++;
            forecast = null;
            return false;
        }

        forecast = worked;
        return isDone;

        void Step()
        {
            isDone = WorkOn(ref worked, start, ofCard, slice, began);
        }
    }

    /// <summary>
    ///     Works on the next forecast of <paramref name="wanted"/>, and shows what it finds. The search
    ///     leaves out a player whose forecast would hold up a frame.
    /// </summary>
    private static void LookForBlock(BlockToLive wanted, long began)
    {
        if (waits < MOST_WAITS && !TryFinish(ref trial, wanted.Start, true, began))
            return;

        int known = wanted.Found.Count;
        wanted.Tell(trial?.Result);
        trial = null;
        waits = 0;

        if (wanted.Found.Count > known)
            ForecastDisplay.ShowBlockToLive(wanted.Found);

        if (wanted.IsDone)
            StopWork();
    }

    /// <summary>
    ///     Does the next part of <paramref name="rehearsal"/>, and returns whether there is more to do. The
    ///     fight can start without the rest when a part throws.
    /// </summary>
    private static bool Rehearse(Rehearsal rehearsal)
    {
        try
        {
            return rehearsal.GoOn();
        }
        catch (Exception ex)
        {
            ForecastService.StandIn(ex, true);
            return false;
        }
    }

    /// <summary>
    ///     Shows the round after the card that <paramref name="cardId"/> names, or the round as it stands
    ///     when there is no card or it was refused, which is the closest thing that is still right. It
    ///     then starts the search for the Block that would save whoever dies in it.
    /// </summary>
    private static void Finish(string? cardId)
    {
        BlockToLive? next;

        if (afterCard?.Result is
            { } result)
        {
            ForecastDisplay.Show(result, Last, cardId, randomHits: afterCard.RandomHits);
            next = SearchFor(afterCard, preview);
        }
        else
        {
            ForecastDisplay.Show(Last, refused: afterCard?.Refused);
            next = SearchFor(round, null);
        }

        if (next?.IsDone != false)
        {
            StopWork();
            return;
        }

        DropWork();
        search = next;
        waits = 0;
    }

    /// <summary>
    ///     Returns the search for the players who die in <paramref name="run"/>, which is of the round
    ///     after <paramref name="hovered"/>, or <see langword="null"/> when that has no result.
    /// </summary>
    private static BlockToLive? SearchFor(ForecastRun? run, (CardModel Card, Creature? Target)? hovered)
    {
        return run?.Result is
            { } result
            ? new BlockToLive(result, Players.Select(p => p.Creature), hovered)
            : null;
    }

    /// <summary>
    ///     Drops what is in progress, apart from the round as it stands.
    /// </summary>
    private static void DropWork()
    {
        afterCard = null;
        search = null;
        trial = null;
    }

    private static void StopWork()
    {
        DropWork();
        if (!listening)
            return;

        listening = false;
        ((SceneTree)Engine.GetMainLoop()).ProcessFrame -= Tick;
    }

    /// <summary>
    ///     Whether any player can still act this turn. After that, the round is under way, and a forecast
    ///     would count what has already happened a second time.
    /// </summary>
    private static bool PlayersCanAct()
    {
        return AnyPlayerIn(PlayerTurnPhase.Play) || AnyPlayerIn(PlayerTurnPhase.AutoPostPlay);
    }

    /// <summary>
    ///     Whether the game is partway through a card, or through what happens as the players' turn starts
    ///     or ends. Some effects keep notes for the hit in progress, and a forecast between two of its
    ///     steps would spoil them.
    /// </summary>
    private static bool EffectsAreRunning()
    {
        RunManager game = RunManager.Instance;
        return game.ActionQueueSynchronizer.CombatState != ActionSynchronizerCombatState.PlayPhase
            || game.ActionExecutor.CurrentlyRunningAction?.State == GameActionState.Executing
            || AnyPlayerIn(PlayerTurnPhase.AutoPostPlay);
    }

    private static bool AnyPlayerIn(PlayerTurnPhase phase)
    {
        IReadOnlyList<Player> players = Players;

        // Every frame of a forecast asks this three times, so it doesn't allocate.
        for (int i = 0; i < players.Count; i++)
        {
            if (players[i].PlayerCombatState?.Phase == phase)
                return true;
        }

        return false;
    }
}
