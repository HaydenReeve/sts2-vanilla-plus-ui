using System;
using System.Collections.Generic;
using System.Reflection;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Knows of the fight only what holds until the round is over, to find out whether another mod's
///     code would do anything to <paramref name="about"/> at any moment of it, or while
///     <paramref name="card"/> is played. <paramref name="lives"/> says whether the creature is alive
///     then, if that is sure.
/// </summary>
internal sealed class AnyMoment(Creature about, CardModel? card, bool? lives) : ICallReader
{
    /// <summary>
    ///     The names of what the code has asked creatures for.
    /// </summary>
    public HashSet<object> Asked { get; } = [];

    /// <summary>
    ///     Whose turn the code runs in, and whether the round has moved on by then, or
    ///     <see langword="null"/> when that isn't sure.
    /// </summary>
    public (CombatSide Side, bool IsNext)? Turn { get; init; }

    public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        if (method.DeclaringType == typeof(Creature))
            Asked.Add(method.Name);

        // The dead leave the combat, but a player who dies stays.
        if (method.Name == "get_Players" && arguments is [ICombatState combat])
            return new Call(PlayersOf(combat, at));

        // While a card is played, all of these are as they are now.
        if ((card is null ? ReadTurn(method, arguments, at) : CardVocabulary.ReadKeywords(method, arguments, at)) is
            { } now)
            return now;

        if (lives is not null
            && method.Name is "get_IsAlive" or "get_IsDead"
            && arguments is [Creature asked]
            && asked == about)
            return new Call(method.Name == "get_IsAlive" == lives ? 1 : 0);

        return CardVocabulary.ReadAnywhere(method, arguments, at)
            ?? (method.DeclaringType!.Namespace == typeof(CreatureCmd).Namespace ? Call.Unreadable : null);
    }

    public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return CardVocabulary.IsChanged(method, arguments, card, at, about);
    }

    public bool IsCurrent(FieldInfo field, object? holder, ITracePoint at)
    {
        return card is null ? IsLasting(field, holder) : IsFixed(field, holder);
    }

    public bool CanWrite(FieldInfo field)
    {
        return CardVocabulary.CanKeep(field);
    }

    public IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method)
    {
        return OtherMods.NotesOf(method);
    }

    // Apart from Read, where what the lambda holds would be made for every call.
    private static object?[] PlayersOf(ICombatState combat, ITracePoint at)
    {
        return at.LookAll(() => combat.Players);
    }

    /// <summary>
    ///     Reads a call that asks how far the fight has come.
    /// </summary>
    private Call? ReadTurn(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return (method.Name, arguments) switch
        {
            ("get_CurrentSide", [ICombatState]) => new Call(Turn is null ? CodeTracer.Unknown : (int)Turn.Value.Side),
            ("get_RoundNumber", [ICombatState fight]) => new Call(NumberOf(fight, () => fight.RoundNumber)),
            ("get_TurnNumber", [PlayerCombatState state]) => new Call(NumberOf(state, () => state.TurnNumber)),
            _ => null,
        };

        object? NumberOf(object counter, Func<int> now)
        {
            return Turn is
                { } turn
                ? at.Look(counter, (method, turn), () => now() + (turn.IsNext ? 1 : 0))
                : CodeTracer.Unknown;
        }
    }

    /// <summary>
    ///     Whether <paramref name="field"/> of <paramref name="holder"/> is <see cref="IsFixed"/>, and the
    ///     end of the turn leaves it alone as well.
    /// </summary>
    public static bool IsLasting(FieldInfo field, object? holder)
    {
        return IsFixed(field, holder)
            && holder switch
            {
                CardPile => field.Name != "_cards",
                CombatHistory => false,
                PlayerCombatState => field.Name is not ("_energy" or "_stars" or "_phase"),
                _ => true,
            };
    }

    /// <summary>
    ///     Whether nothing in a round changes <paramref name="field"/> of <paramref name="holder"/> but a
    ///     model that keeps notes there.
    /// </summary>
    public static bool IsFixed(FieldInfo field, object? holder)
    {
        return holder switch
        {
            Creature => field.Name is not ("_currentHp" or "_maxHp" or "_block" or "_powers"),
            PowerModel => field.Name != "_amount",
            CombatState => field.Name is not ("_enemies" or "_allies"),
            _ => true,
        };
    }
}
