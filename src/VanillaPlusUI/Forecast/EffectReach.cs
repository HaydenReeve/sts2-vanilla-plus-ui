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
///     Whom the code of a model can change: the creature that holds it, that creature's foes, and the
///     others on its side.
/// </summary>
internal readonly record struct Reach(bool Holder, bool Foes, bool Friends);

/// <summary>
///     Finds whom the code of a model can change, once per type. It never looks at
///     the fight, so any thread can ask. A command counts wherever it stands in the code, as one that
///     waits for a condition may still run.
/// </summary>
/// <param name="model">Stands for the model.</param>
/// <param name="owner">Stands for the creature that has the model.</param>
internal sealed class EffectReach(Stub model, Stub owner) : ICallReader
{
    private static readonly ConcurrentDictionary<(Type, IReadOnlyCollection<string>), Reach> known = new();

    /// <summary>
    ///     The commands that only ever help whom they name.
    /// </summary>
    private static readonly HashSet<string> helping =
    [
        nameof(CreatureCmd.GainBlock), nameof(CreatureCmd.Heal), nameof(CreatureCmd.GainMaxHp),
        nameof(OstyCmd.Summon),
    ];

    private bool holder;
    private bool foes;
    private bool friends;

    /// <summary>
    ///     Returns whom a model of <paramref name="type"/> can change in any of its
    ///     <paramref name="hooks"/>. It keeps the answer for as long as that list is the same object.
    /// </summary>
    public static Reach Of(Type type, IReadOnlyCollection<string> hooks)
    {
        return known.GetOrAdd((type, hooks), static k => Read(k.Item1, k.Item2));
    }

    /// <summary>
    ///     Forgets what rests on which mods are there.
    /// </summary>
    public static void Forget()
    {
        known.Clear();
    }

    private static Reach Read(Type type, IReadOnlyCollection<string> hooks)
    {
        Stub creature = new(typeof(Creature));
        Stub player = new(typeof(Player));
        Stub model = new(type);
        Trace held = Trace
            .Empty.With(model, "_owner", type.IsAssignableTo(typeof(PowerModel)) ? creature : player)
            .With(creature, "<Player>k__BackingField", player)
            .With(player, "<Creature>k__BackingField", creature);
        EffectReach reach = new(model, creature);

        // An orb and a card have hooks that no other model has.
        foreach (MethodInfo method in OverrideFinder.OverridesIn(type, hooks, typeof(AbstractModel).Assembly))
        {
            IEnumerable<object?> given = method.GetParameters().Select(_ => CodeTracer.Unknown);
            // What the code does with a number of things that nobody knows can't be followed to its end.
            if (ModelCode.Follow(new CodeTracer(reach), method, [model, .. given], held) is null)
                reach.Search(method, type);
        }

        return new Reach(reach.holder, reach.foes, reach.friends);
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

        if (ItsOwn(method, arguments) is
                { } own
            && at.Follow(own, [model, .. own.GetParameters().Select(_ => CodeTracer.Unknown)]) is not null)
            return new Call(CodeTracer.Unknown);

        holder = true;
        ParameterInfo? target = Array.Find(
            method.GetParameters(),
            p => p.Name is "target" or "targets" or "creature" or "creatures"
        );
        // A power that counts itself down only changes its holder.
        if (target is null
                ? method.Name != nameof(PowerCmd.ModifyAmount) || !arguments.Contains(model)
                : !Equals(arguments[target.Position], owner))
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
    ///     Returns the code of the model that a call to <paramref name="method"/> runs, when that is all it
    ///     does: a card that it plays, or an orb that it triggers. A card of the game's own that plays the
    ///     top of the draw pile waits to be there.
    /// </summary>
    private MethodInfo? ItsOwn(MethodBase method, IReadOnlyList<object?> arguments)
    {
        const BindingFlags INSTANCE = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        Type type = model.Type!;
        bool playsItself = type.IsAssignableTo(typeof(CardModel))
            && ((method.Name == nameof(CardCmd.AutoPlay) && arguments.Contains(model))
                || (method.Name == nameof(CardPileCmd.AutoPlayFromDrawPile)
                    && type.Assembly == typeof(CardModel).Assembly));
        return playsItself ? type.GetMethod("OnPlay", INSTANCE) :
            UnreadEffects.TriggersOrb(method) && Equals(arguments[0], model) ? type.GetMethod(
                nameof(OrbModel.Passive),
                INSTANCE
            ) : null;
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

                    if (!Changes(called))
                        continue;

                    holder = true;
                    if (!helping.Contains(called.Name))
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
            holder = foes = friends = true;

        bool IsOfMod(Type declarer)
        {
            return declarer.Assembly == type.Assembly && type.Assembly != typeof(AbstractModel).Assembly;
        }
    }
}
