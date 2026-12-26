using System.Collections.Generic;
using System.Reflection;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Knows of the fight only what holds until the round is over, to find out whether another mod's
///     code would do anything to <paramref name="about"/> at any moment of it, or while
///     <paramref name="card"/> is played. <paramref name="lives"/> says that the creature is alive
///     then.
/// </summary>
internal sealed class AnyMoment(Creature about, CardModel? card, bool lives) : ICallReader
{
    /// <summary>
    ///     The names of what the code has asked creatures for.
    /// </summary>
    public HashSet<object> Asked { get; } = [];

    public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        if (method.DeclaringType == typeof(Creature))
            Asked.Add(method.Name);

        // The dead leave the combat, but a player who dies stays.
        if (method.Name == "get_Players" && arguments is [ICombatState combat])
            return new Call(PlayersOf(combat, at));

        if (lives && method.Name is "get_IsAlive" or "get_IsDead" && arguments is [Creature asked] && asked == about)
            return new Call(method.Name == "get_IsAlive" ? 1 : 0);

        return CardVocabulary.ReadAnywhere(method, arguments, at)
            ?? (method.DeclaringType!.Namespace == typeof(CreatureCmd).Namespace ? Call.Unreadable : null);
    }

    public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return CardVocabulary.IsChanged(method, arguments, card, at, about);
    }

    public bool IsCurrent(FieldInfo field, object? holder, ITracePoint at)
    {
        return IsFixed(field, holder);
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
