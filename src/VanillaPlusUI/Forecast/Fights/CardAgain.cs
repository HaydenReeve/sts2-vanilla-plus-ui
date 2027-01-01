using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     A step in which the code of a model plays <paramref name="Card"/> by itself, on
///     <paramref name="Target"/> or on whom the game picks. <see cref="AutoPlays"/> forecasts it.
/// </summary>
/// <param name="Card">The live card.</param>
/// <param name="Target">
///     Whom the code names, or <see langword="null"/> when it leaves that to the game.
/// </param>
/// <param name="Written">
///     What the code has written down by then. See <see cref="Trace.Memory"/>.
/// </param>
internal sealed record CardAgain(
    CardModel Card,
    Creature? Target,
    ImmutableDictionary<(object Holder, object Name), object?> Written
)
{
    /// <summary>
    ///     Reads a call that plays a card, or that finds the card to play, at <paramref name="step"/>. It
    ///     returns <see langword="null"/> for any other. Once the card is played, only the forecast knows
    ///     the fight, so code that goes on to look at it can't be read.
    /// </summary>
    /// <remarks>
    ///     Until the players discard their hands, every card is where the live fight has it. Chance decides
    ///     nothing when there is only one card to pick from.
    /// </remarks>
    public static Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at, RoundStep step)
    {
        if (at.Steps.Any(s => s is CardAgain))
            return LooksAtFight(method) && !CardVocabulary.OnlyShows(method) ? Call.Unreadable : null;

        bool isEnding = step is >= RoundStep.PlayerTurnEndVeryEarly and <= RoundStep.PlayerTurnEnd;
        return (method.Name, arguments) switch
        {
            (nameof(ListExtensions.StableShuffle) or nameof(ListExtensions.UnstableShuffle), [object?[] items, _]) =>
                new Call(items.Length > 1 ? CodeTracer.Unknown : items),
            ("get_" + nameof(CardModel.IsInCombat), [CardModel card]) when isEnding =>
                new Call(at.Look(card, method, () => card.IsInCombat ? 1 : 0)),
            (nameof(CardCmd.AutoPlay), _) when method.DeclaringType == typeof(CardCmd) =>
                isEnding ? Play(new Command(method, arguments, at), at) : Call.Unreadable,
            _ => null,
        };
    }

    private static Call Play(Command command, ITracePoint at)
    {
        return command["card"] is CardModel card
            && command["target"] is null or Creature
            && command["type"] is (int)AutoPlayType.Default
            && command["skipXCapture"] is 0
                ? new Call(null, [new CardAgain(card, command["target"] as Creature, NotesIn(at.Memory))])
                : Call.Unreadable;
    }

    /// <summary>
    ///     Returns the part of <paramref name="memory"/> that the code of anything else can find, in which a
    ///     list only counts as changed.
    /// </summary>
    private static ImmutableDictionary<(object, object), object?> NotesIn(
        ImmutableDictionary<(object Holder, object Name), object?> memory
    )
    {
        return memory
            .RemoveRange(memory.Keys.Where(k => k.Holder is Stub && k.Holder != CodeTracer.Anything))
            .SetItems(
                memory
                    .Where(m => m.Key.Holder is not Stub && m.Value is object?[])
                    .Select(m => KeyValuePair.Create(m.Key, (object?)CodeTracer.Unknown))
            );
    }

    private static bool LooksAtFight(MethodBase method)
    {
        return method.DeclaringType is
                { } type
            && (type == typeof(Creature)
                || type == typeof(OrbQueue)
                || type == typeof(CardPile)
                || type == typeof(CombatHistory)
                || type.Namespace == typeof(CreatureCmd).Namespace
                || method.Name == "get_" + nameof(PowerModel.Amount));
    }
}
