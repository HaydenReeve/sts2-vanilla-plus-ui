using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Knows whether the players may draw cards before the forecast ends, for an effect that waits for
///     them. The next hand comes after it, so few things do. A player who has one counts as filling a
///     hand.
/// </summary>
internal static class Draws
{
    // The clean-up puts fields above properties, so what other fields read has to be a field.
    private static readonly string[] answering =
    [
        nameof(AbstractModel.AfterCardDrawnEarly), nameof(AbstractModel.AfterCardDrawn),
        nameof(AbstractModel.AfterShuffle),
    ];

    /// <summary>
    ///     What may draw cards between the end of the players' turn and the start of their next.
    /// </summary>
    private static readonly OverrideFinder drawing = new(
        typeof(AbstractModel).Assembly,
        [
            .. UnreadEffects.Acting.Except(answering), nameof(AbstractModel.AfterDamageReceived),
            nameof(AbstractModel.AfterDeath), nameof(AbstractModel.AfterHandEmptied),
        ],
        MayDraw
    );

    private static readonly OverrideFinder acting = new(
        typeof(AbstractModel).Assembly,
        answering,
        UnreadEffects.ChangesHpOrBlock
    );

    private static readonly OverrideFinder actingOtherwise = new(
        typeof(AbstractModel).Assembly,
        UnreadEffects.Acting.Except(answering),
        UnreadEffects.ChangesHpOrBlock
    );

    /// <summary>
    ///     Stands for a drawn card that isn't the one that waits for it.
    /// </summary>
    private static readonly Stub otherCard = new(typeof(CardModel));

    /// <summary>The hooks that answer a draw.</summary>
    public static IReadOnlyCollection<string> Answering => answering;

    /// <summary>
    ///     Reads everything here about <paramref name="type"/>, so that later calls find it.
    /// </summary>
    public static void ReadAhead(Type type)
    {
        WaitsForDraws(type);
        drawing.Matches(type);
    }

    /// <summary>
    ///     Whether a draw can run out the draw pile of <paramref name="player"/>. A hand is never
    ///     large enough for a pile of ten cards.
    /// </summary>
    public static bool MayShuffle(Player player)
    {
        return PileType.Draw.GetPile(player).Cards.Count < CardPile.MaxCardsInHand;
    }

    /// <summary>
    ///     Whether a draw can bring <paramref name="card"/>. What is in the hand is discarded first.
    /// </summary>
    public static bool MayBeDrawn(CardModel card)
    {
        return card.Pile?.Type switch
        {
            PileType.Draw => true,
            PileType.Discard or PileType.Hand => MayShuffle(card.Owner),
            _ => false,
        };
    }

    /// <summary>
    ///     Whether a drawn card is all that makes a model of <paramref name="type"/> change HP or block.
    /// </summary>
    public static bool WaitsForDraws(Type type)
    {
        return acting.Matches(type) && !actingOtherwise.Matches(type);
    }

    /// <summary>
    ///     Whether anyone may draw a card before the forecast ends, once <paramref name="played"/> has been.
    /// </summary>
    public static bool MayCome(ICombatState combat, PlayedCard? played)
    {
        return combat.Players.Any(p => p.Creature.IsAlive && Count(p, combat, played) > 0);
    }

    /// <summary>
    ///     Returns the most cards that the players may draw between them before the forecast ends, once
    ///     <paramref name="played"/> has been.
    /// </summary>
    public static int Most(ICombatState combat, PlayedCard? played)
    {
        return combat.Players.Where(p => p.Creature.IsAlive).Sum(p => Count(p, combat, played));
    }

    /// <summary>
    ///     Whether <paramref name="effect"/>, which <paramref name="holder"/> has, may act within the next
    ///     <paramref name="draws"/> cards that the players draw.
    /// </summary>
    public static bool MaySetOff(AbstractModel effect, Creature holder, ICombatState combat, int draws)
    {
        // Which card comes next is hidden, and so is who draws it first.
        object? next = effect is CardModel card && !MayBeDrawn(card) ? otherCard : CodeTracer.Unknown;
        return KnownAnswers.Get(
            combat,
            (nameof(MaySetOff), effect, draws, next),
            true,
            reads => ActsWithin(effect, holder, next, draws, reads)
        );
    }

    /// <summary>
    ///     Follows what <paramref name="effect"/> does for one drawn card after another, each from what the
    ///     last one left, and returns whether it may do something within <paramref name="draws"/> of them.
    ///     Each of them is <paramref name="card"/>.
    /// </summary>
    private static bool ActsWithin(AbstractModel effect, Creature holder, object? card, int draws, Reads reads)
    {
        CodeTracer tracer = new(new AnyMoment(holder, null, null), reads);
        List<MethodInfo> hooks = Answering.Select(h => OwnHook(effect.GetType(), h)).OfType<MethodInfo>().ToList();
        Trace left = Trace.Empty;

        for (int drawn = 0; drawn < draws; drawn++)
        {
            foreach (MethodInfo hook in hooks)
            {
                IEnumerable<object?> given = hook
                    .GetParameters()
                    .Select(p => p.ParameterType == typeof(CardModel) ? card : CodeTracer.Unknown);
                object?[] values = [effect, .. given];
                if (ModelCode.Follow(tracer, hook, values, left) is not
                        {
                            Steps.Count: 0,
                        } trace)
                    return true;

                left = trace;
            }
        }

        return false;
    }

    /// <summary>
    ///     Returns the most cards that <paramref name="player"/> may draw before the forecast ends. A card
    ///     that makes someone draw now has no forecast while something waits for draws.
    /// </summary>
    private static int Count(Player player, ICombatState combat, PlayedCard? played)
    {
        return player.Creature.Powers.Concat(UnreadEffects.HeldBy(player)).Any(m => drawing.Matches(m.GetType()))
            || RulesMayDraw(combat, played)
                ? CardPile.MaxCardsInHand
                : 0;
    }

    /// <summary>
    ///     Whether a rule of the run may draw cards once it has seen <paramref name="played"/>.
    /// </summary>
    private static bool RulesMayDraw(ICombatState combat, PlayedCard? played)
    {
        return combat
            .IterateHookListeners()
            .Any(l => l is not BadgeModel
                && FightCode.HolderOf(l) is null
                && drawing.Matches(l.GetType())
                && ModelCode.ActsWithoutDraws(l, combat, played)
            );
    }

    /// <summary>
    ///     Whether a call to <paramref name="method"/> can draw cards, by itself or through a card that it
    ///     plays.
    /// </summary>
    private static bool MayDraw(MethodBase method)
    {
        Type? type = method.DeclaringType;
        return (type == typeof(CardPileCmd)
                && (method.Name.StartsWith(nameof(CardPileCmd.Draw), StringComparison.Ordinal)
                    || method.Name == nameof(CardPileCmd.AutoPlayFromDrawPile)))
            || (type == typeof(CardCmd) && method.Name is nameof(CardCmd.AutoPlay) or nameof(CardCmd.DiscardAndDraw));
    }

    /// <summary>
    ///     Returns the <paramref name="hook"/> of <paramref name="type"/>, or <see langword="null"/> when
    ///     it has no code of its own there.
    /// </summary>
    private static MethodInfo? OwnHook(Type type, string hook)
    {
        return type.GetMethod(hook) is
            {
                DeclaringType: var declarer,
            } method
            && declarer != typeof(AbstractModel)
                ? method
                : null;
    }
}
