using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     Forecasts a card that something plays by itself as the players' turn ends. It reads the card as
///     <see cref="CardPlays"/> does for a preview, and plays it among the other effects of the turn.
///     The live fight has to answer for the card still, so everyone is in doubt once a creature has
///     died, a power has come or gone, or another card has been played since the turn began to end.
/// </summary>
/// <param name="combat">The live combat.</param>
/// <param name="map">Finds each creature of the ledger.</param>
/// <param name="start">The fight as the round begins.</param>
/// <param name="stages">Says whether the fight goes on.</param>
/// <param name="turns">Says who takes another turn.</param>
/// <param name="code">
///     Reads the code of the round, and hears of what the card leaves in doubt for the rest of it.
/// </param>
/// <param name="scopeFor">
///     Returns the readers that go by the card.
/// </param>
/// <param name="shared">
///     What answers a change ahead of those, whatever card is played. The counts of what a turn has
///     seen go up there, before an effect that answers the same loss can deal more damage.
/// </param>
internal sealed class AutoPlays
(
    ICombatState combat,
    CreatureMap map,
    Ledger start,
    GameTurnStages stages,
    PlayerTurns turns,
    FightCode code,
    Func<PlayedCard, CardScope> scopeFor,
    IReadOnlyList<IReactiveReader> shared
)
{
    /// <summary>
    ///     The most ways that the card and its target can turn out, each of which the rest of the round is
    ///     worked out for.
    /// </summary>
    private const int MOST_WAYS = 24;

    /// <summary>
    ///     A note on a player that something has played one of their cards since the turn began to end.
    /// </summary>
    private const string PLAYED = "card played again";

    /// <summary>
    ///     What the game runs as the players' turn ends, before they discard their hands.
    /// </summary>
    private static readonly string[] ending =
    [
        nameof(AbstractModel.AfterAutoPostPlayPhaseEntered), nameof(AbstractModel.BeforeSideTurnEndVeryEarly),
        nameof(AbstractModel.BeforeSideTurnEndEarly), nameof(AbstractModel.BeforeSideTurnEnd),
    ];

    /// <summary>
    ///     What may change a player's energy or Stars as their turn ends, which the forecast doesn't
    ///     follow.
    /// </summary>
    private static readonly OverrideFinder energizers = new(
        typeof(AbstractModel).Assembly,
        [
            .. ending, nameof(AbstractModel.AfterBlockGained), nameof(AbstractModel.AfterDamageGiven),
            nameof(AbstractModel.AfterDamageReceived), nameof(AbstractModel.AfterCurrentHpChanged),
            nameof(AbstractModel.AfterPowerAmountChanged),
        ],
        m => m.DeclaringType == typeof(PlayerCmd)
    );

    /// <summary>
    ///     Returns what happens as <paramref name="by"/> plays one of the cards in <paramref name="again"/>.
    ///     Everyone is in doubt past <see cref="MOST_WAYS"/>.
    /// </summary>
    public IReadOnlyList<ForecastEffect> Play(CardAgain again, AbstractModel by, Ledger ledger)
    {
        List<IGrouping<CardModel, CardModel>> cards = [.. again.Cards.GroupBy(c => c)];
        int enemies = ledger.Alive(Side.Enemy).Count();
        return cards.Sum(c => c.Key.TargetType == TargetType.AnyEnemy ? enemies : 1) > MOST_WAYS
            ? InDoubt(by, ledger)
            : [new Chance([.. cards.Select(c => (c.Count(), Play(c.Key, again, by, ledger)))])];
    }

    private IReadOnlyList<ForecastEffect> Play(CardModel card, CardAgain again, AbstractModel by, Ledger ledger)
    {
        if (!ledger[CreatureMap.IdOf(card.Owner.Creature)].IsAlive || !stages.FightContinues(ledger))
            return [];

        if (card.TargetType == TargetType.AnyAlly
            || !HasSamePowers(ledger)
            || !KnownAnswers.Keep(combat, (nameof(CanPlay), card), () => CanPlay(card)))
            return InDoubt(by, ledger);

        AutoPlayed how = new(
            Trace.Empty with { Memory = again.Written },
            !ledger.Equals(start),
            KnownAnswers.Keep(combat, (nameof(MovesCards), by), () => !MovesCards(by))
        );
        if (card.TargetType != TargetType.AnyEnemy)
            return PlayOn(null);

        return
        [
            new RandomChoice(
                l => l.Alive(Side.Enemy).Select(e => e.Id).Where(e => stages.CanBeHit(e, l)).ToList(),
                e => PlayOn(map[e])
            ),
        ];

        IReadOnlyList<ForecastEffect> PlayOn(Creature? target)
        {
            (PlayedCard Card, IReadOnlyList<LeaveOut> Marks)? read = KnownAnswers.Keep(
                combat,
                (nameof(AutoPlays), card, target, how.HasChanges, KnownAnswers.Values.Of(how.Before)),
                () => Read(card, target, how)
            );
            return read is var (played, marks) ? Effects(played, marks, by, ledger) : InDoubt(by, ledger);
        }
    }

    /// <summary>
    ///     Returns what the card does, and whom it makes something else reach later in the round that
    ///     nobody can follow. This is <see langword="null"/> when nobody can say what the card does.
    /// </summary>
    private (PlayedCard, IReadOnlyList<LeaveOut>)? Read(CardModel card, Creature? target, AutoPlayed how)
    {
        return CardPlays.Read(card, target, combat, how) is
            {
                Play.Steps:
                { } steps,
                Returns: false,
            } played
            && !steps.OfType<CardPower>().Any(p => ActsNow(p.PowerId))
                ? (played,
                    UnreadEffects
                        .Find(combat, turns.Again, played)
                        .SelectMany(f => f.Value.Select(s => new LeaveOut(f.Key, s)))
                        .ToList())
                : null;
    }

    /// <summary>
    ///     Returns what happens as <paramref name="by"/> plays the card. Every branch hears of what the
    ///     card leaves in doubt, and for one without the card that only costs an answer.
    ///     <paramref name="by"/> gets no mark, because its own code is followed, and finds all of this in
    ///     doubt if it acts again.
    /// </summary>
    private IReadOnlyList<ForecastEffect> Effects(
        PlayedCard played,
        IReadOnlyList<LeaveOut> marks,
        AbstractModel by,
        Ledger ledger
    )
    {
        code.InDoubt = code.InDoubt.SetItems(played.InDoubt.Memory);
        CardScope scope = scopeFor(played);
        CreatureId owner = played.Play.Owner;
        string source = by.Id.ToString();
        return
        [
            new ChangePower(owner, PLAYED, 1),
            new AutoPlay(
                source,
                [.. scope.Effects.SelectMany(e => e.Read(RoundStep.CardPlay, owner, ledger))],
                [.. shared, .. scope.Reactors]
            ),
            .. marks.Where(m => m.Source != source),
        ];
    }

    /// <summary>
    ///     Marks everyone, because nobody can say what the card that <paramref name="by"/> plays does.
    /// </summary>
    public static IReadOnlyList<ForecastEffect> InDoubt(AbstractModel by, Ledger ledger)
    {
        return ledger.Creatures.Select(c => new LeaveOut(c.Id, by.Id.ToString())).ToList();
    }

    /// <summary>
    ///     Whether the game would play <paramref name="card"/>, in which every listener has a say. One in
    ///     the hand would leave it, and the first card of a turn can change who takes the next. One that
    ///     costs X also has to find the energy or the Stars that its owner has now.
    /// </summary>
    private bool CanPlay(CardModel card)
    {
        return card.Pile is
            {
                Type: not PileType.Hand,
            }
            && !card.Keywords.Contains(CardKeyword.Unplayable)
            && !TurnReaders.LosesHand(card.Owner, null)
            && !((card.EnergyCost.CostsX || card.HasStarCostX)
                && combat.IterateHookListeners().Any(l => energizers.Matches(l.GetType())))
            && Hook.ShouldPlay(combat, card, out _, AutoPlayType.Default);
    }

    /// <summary>
    ///     Whether anything but <paramref name="by"/> may move a card as the turn ends.
    /// </summary>
    private bool MovesCards(AbstractModel by)
    {
        return combat
            .IterateHookListeners()
            .Any(l => l.Id != by.Id && Acts(l.GetType()) && UnreadEffects.MayMoveCards(l.GetType()));
    }

    /// <summary>
    ///     Whether the power with <paramref name="key"/> acts as the turn ends, which it may or may not do
    ///     in the turn that it is given in the middle of.
    /// </summary>
    private static bool ActsNow(string key)
    {
        return Acts(PowerKeys.ModelOf(key).GetType());
    }

    private static bool Acts(Type type)
    {
        return ending.Any(h => ModelCode.Answers(type, h));
    }

    /// <summary>
    ///     Whether the same creatures live as when the round began, each with the same powers.
    /// </summary>
    private bool HasSamePowers(Ledger ledger)
    {
        return ledger.Creatures.All(c => c.IsAlive == start[c.Id].IsAlive
            && c.Powers.Keys.SequenceEqual(start[c.Id].Powers.Keys)
        );
    }
}
