using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Forecasts and draws the round once before a fight's first turn, and then plays each card of the
///     deck that this session hasn't seen. .NET gets the code for each kind of effect ready the first
///     time it runs, which would show as a hitch during a turn. It does a little in each frame,
///     because the room can already be on screen.
/// </summary>
internal sealed class Rehearsal
{
    /// <summary>
    ///     How often one part may wait for answers before the rehearsal moves on without it.
    /// </summary>
    private const int MOST_WAITS = 8;

    /// <summary>
    ///     The cards that a rehearsal has played this session.
    /// </summary>
    private static readonly HashSet<Type> rehearsed = new();

    private static readonly TimeSpan slice = TimeSpan.FromMilliseconds(0.25);

    /// <summary>
    ///     The cards still to play, or <see langword="null"/> while the round itself comes first.
    /// </summary>
    private Queue<CardModel>? cards;

    private ForecastRun? run;
    private int waits;

    /// <summary>
    ///     Does what fits in one frame, and returns whether there is more to do.
    /// </summary>
    public bool GoOn()
    {
        ForecastRun? worked = run;
        bool isDone = false;

        // Without every answer, what the step worked out is worth nothing, so nothing moves on.
        bool isKnown = KnownAnswers.TryWith(() => isDone = cards is null
            ? WorkOnRound(ref worked)
            : WorkOnCard(ref worked, cards.Peek())
        );
        run = isKnown ? worked : null;
        if (isKnown ? !isDone : ++waits < MOST_WAITS)
            return true;

        if (cards is null)
        {
            Draw(run?.Result);
            cards = NewCards();
        }
        else
            rehearsed.Add(cards.Dequeue().GetType());

        run = null;
        waits = 0;
        return cards.Count > 0;
    }

    /// <summary>
    ///     Starts the part in progress again, because the fight has changed under it.
    /// </summary>
    public void StartAgain()
    {
        run = null;
    }

    private static bool WorkOnRound(ref ForecastRun? run)
    {
        if (run is not null)
            return ForecastService.Advance(run, slice);

        run = ForecastService.Start(new WarmUpReader());
        return run is null;
    }

    /// <summary>
    ///     Plays <paramref name="card"/> and works on the round after it for one slice. What the card
    ///     itself does comes first, and the rest of the round has been forecast before.
    /// </summary>
    private static bool WorkOnCard(ref ForecastRun? run, CardModel card)
    {
        if (run is not null)
        {
            ForecastService.Advance(run, slice);
            return true;
        }

        Creature? target = card.CombatState?.Creatures.FirstOrDefault(c => card.IsValidTarget(c));
        card.CanPlayTargeting(target);
        run = ForecastService.Start(card, target);
        return run is null;
    }

    private static void Draw(ForecastResult? forecast)
    {
        if (forecast is null)
            return;

        ForecastDisplay.Show(forecast);
        RoundFollower.Rehearse(forecast);
        ForecastDisplay.Show(null);
    }

    private static Queue<CardModel> NewCards()
    {
        Player? me = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState());
        IEnumerable<CardModel> deck = me?.PlayerCombatState?.AllCards ?? [];
        return new Queue<CardModel>(deck.Where(c => !rehearsed.Contains(c.GetType())).DistinctBy(c => c.GetType()));
    }
}
