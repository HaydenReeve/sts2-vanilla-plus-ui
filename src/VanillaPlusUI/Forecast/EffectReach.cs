using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Finds whom the code of a model can change apart from its holder, once per type. It never looks at
///     the fight, so any thread can ask. A command counts wherever it stands in the code, as one that
///     waits for a condition may still run.
/// </summary>
/// <param name="model">Stands for the model.</param>
/// <param name="owner">Stands for the creature that has the model.</param>
internal sealed class EffectReach(Stub model, Stub owner) : ICallReader
{
    private static readonly ConcurrentDictionary<Type, (bool Foes, bool Friends)> known = new();

    /// <summary>
    ///     The commands that only ever help whom they name.
    /// </summary>
    private static readonly HashSet<string> helping =
    [
        nameof(CreatureCmd.GainBlock), nameof(CreatureCmd.Heal), nameof(CreatureCmd.GainMaxHp),
        nameof(OstyCmd.Summon),
    ];

    private bool foes;
    private bool friends;

    /// <summary>
    ///     Returns whether a model of <paramref name="type"/> can change the holder's foes, and whether it
    ///     can change others on the holder's side, in any of its <paramref name="hooks"/>.
    /// </summary>
    public static (bool Foes, bool Friends) Of(Type type, IReadOnlyCollection<string> hooks)
    {
        return known.GetOrAdd(type, static (t, asked) => Read(t, asked), hooks);
    }

    /// <summary>
    ///     Forgets what rests on which mods are there.
    /// </summary>
    public static void Forget()
    {
        known.Clear();
    }

    private static (bool Foes, bool Friends) Read(Type type, IReadOnlyCollection<string> hooks)
    {
        Stub creature = new(typeof(Creature));
        Stub player = new(typeof(Player));
        Stub model = new(type);
        Trace held = Trace
            .Empty.With(model, "_owner", type.IsAssignableTo(typeof(PowerModel)) ? creature : player)
            .With(creature, "<Player>k__BackingField", player)
            .With(player, "<Creature>k__BackingField", creature);
        EffectReach reach = new(model, creature);

        foreach (string hook in hooks.Where(h => ModelCode.Answers(type, h)))
        {
            MethodInfo method = ModelCode.HookOf(type, hook);
            IEnumerable<object?> given = method.GetParameters().Select(_ => CodeTracer.Unknown);
            // What the code does with a number of things that nobody knows can't be followed to its end.
            if (ModelCode.Follow(new CodeTracer(reach), method, [model, .. given], held) is null)
                reach.Search(method, type);
        }

        return (reach.foes, reach.friends);
    }

    /// <inheritdoc/>
    public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        Type type = method.DeclaringType!;
        if (type == typeof(AttackCommand))
            return new Call(CodeTracer.Unknown);

        if (CardVocabulary.ReadAnywhere(method, arguments, at) is
            { } shared)
            return shared;

        if (type.Namespace != typeof(CreatureCmd).Namespace && !UnreadEffects.TriggersOrb(method))
            return null;

        if (!Changes(method))
            return new Call(CodeTracer.Unknown);

        if (PlaysItself(method, arguments)
            && model.Type!.GetMethod("OnPlay", BindingFlags.Instance | BindingFlags.NonPublic) is
                { } play
            && at.Follow(play, [model, .. play.GetParameters().Select(_ => CodeTracer.Unknown)]) is not null)
            return new Call(CodeTracer.Unknown);

        ParameterInfo? target = Array.Find(
            method.GetParameters(),
            p => p.Name is "target" or "targets" or "creature" or "creatures"
        );
        if (target is null || !Equals(arguments[target.Position], owner))
            Note(method);

        return new Call(CodeTracer.Unknown);
    }

    /// <inheritdoc/>
    public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return false;
    }

    /// <inheritdoc/>
    public bool IsCurrent(FieldInfo field, object? holder, ITracePoint at)
    {
        return false;
    }

    /// <inheritdoc/>
    public bool CanWrite(FieldInfo field)
    {
        return true;
    }

    /// <inheritdoc/>
    public IReadOnlyCollection<FieldInfo> NotesOf(MethodBase method)
    {
        return [];
    }

    /// <summary>
    ///     Whether <paramref name="method"/> changes a creature, or plays a card or an orb that can.
    /// </summary>
    private static bool Changes(MethodBase method)
    {
        return UnreadEffects.ChangesHpOrBlock(method)
            || UnreadEffects.TriggersOrb(method)
            || (method.DeclaringType == typeof(PowerCmd)
                && method.Name is nameof(PowerCmd.Apply) or nameof(PowerCmd.ModifyAmount))
            // A card with Sly plays itself.
            || (method.DeclaringType == typeof(CardCmd)
                && method.Name is nameof(CardCmd.Discard) or nameof(CardCmd.DiscardAndDraw));
    }

    /// <summary>
    ///     Whether the model is a card that this call plays. One of the game's own that plays the top of the
    ///     draw pile waits to be there.
    /// </summary>
    private bool PlaysItself(MethodBase method, IReadOnlyList<object?> arguments)
    {
        return model.Type!.IsAssignableTo(typeof(CardModel))
            && ((method.Name == nameof(CardCmd.AutoPlay) && arguments.Contains(model))
                || (method.Name == nameof(CardPileCmd.AutoPlayFromDrawPile)
                    && model.Type.Assembly == typeof(CardModel).Assembly));
    }

    private void Note(MethodBase method)
    {
        if (helping.Contains(method.Name))
            friends = true;
        else
            foes = true;
    }

    /// <summary>
    ///     Counts every command that <paramref name="method"/> leads to in its own code, or in that of its
    ///     mod, as one that may change another creature, unless it helps whom it names. What nobody can
    ///     follow may reach anyone.
    /// </summary>
    private void Search(MethodInfo method, Type type)
    {
        bool isLost = CodeSearch.Reaches(
            method,
            200,
            (_, code) =>
            {
                foreach (MethodBase called in CodeSearch.CallsIn(code))
                {
                    if (CodeSearch.IsReflection(called))
                        return true;

                    if (Changes(called) && !helping.Contains(called.Name))
                        Note(called);
                }

                return false;
            },
            called => called.DeclaringType is
                { } declarer
                && (declarer == type || declarer.DeclaringType == type || IsOfMod(declarer))
                    ? [OverrideFinder.VersionIn(type, called)]
                    : []
        );
        if (isLost)
            foes = friends = true;

        bool IsOfMod(Type declarer)
        {
            return declarer.Assembly == type.Assembly && type.Assembly != typeof(AbstractModel).Assembly;
        }
    }
}
