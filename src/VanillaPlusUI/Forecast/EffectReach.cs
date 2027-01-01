using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Whom the code of a model can change: the creature that holds it, that creature's foes, and the
///     others on its side. <paramref name="Blocks"/> says that it may give any of them block.
/// </summary>
internal readonly record struct Reach(bool Holder, bool Foes, bool Friends, bool Blocks = false)
{
    /// <summary>Everyone in the fight.</summary>
    public static readonly Reach All = new(true, true, true, true);

    public static Reach operator |(Reach one, Reach other)
    {
        return new Reach(
            one.Holder || other.Holder,
            one.Foes || other.Foes,
            one.Friends || other.Friends,
            one.Blocks || other.Blocks
        );
    }
}

/// <summary>
///     Finds whom the code of a model can change, once per type. It never looks at
///     the fight, so any thread can ask. A command counts wherever it stands in the code, as one that
///     waits for a condition may still run.
/// </summary>
/// <param name="model">Stands for the model.</param>
/// <param name="owner">Stands for the creature that has the model.</param>
internal sealed class EffectReach(Stub model, Stub owner) : ICallReader
{
    private static readonly ConcurrentDictionary<(Type, IReadOnlyCollection<string>, bool), Reach> known = new();
    private static readonly ConcurrentDictionary<MethodInfo, Reach> patches = new();

    /// <summary>
    ///     The commands that only ever help whom they name.
    /// </summary>
    private static readonly HashSet<string> helping =
    [
        nameof(CreatureCmd.GainBlock), nameof(CreatureCmd.Heal), nameof(CreatureCmd.GainMaxHp),
        nameof(OstyCmd.Summon),
    ];

    /// <summary>
    ///     The kinds of model that write down who has them.
    /// </summary>
    private static readonly Type[] holdersKnown =
        [typeof(PowerModel), typeof(RelicModel), typeof(OrbModel), typeof(CardModel)];

    /// <summary>
    ///     The methods that the trace can't follow, which <see cref="Search"/> has been through.
    /// </summary>
    private readonly HashSet<MethodBase> searched = [];

    private Reach found;

    /// <summary>
    ///     Whether what other mods add to the game's commands counts, apart from those that change a
    ///     creature, which <see cref="Readers.PatchReader"/> asks about as they happen.
    /// </summary>
    private bool countsPatches;

    /// <summary>
    ///     Returns whom a model of <paramref name="type"/> can change in any of its
    ///     <paramref name="hooks"/>, which are always the same object. <paramref name="patched"/> says that
    ///     what other mods add to the commands it uses counts too.
    /// </summary>
    public static Reach Of(Type type, IReadOnlyCollection<string> hooks, bool patched = false)
    {
        return known.GetOrAdd((type, hooks, patched), static k => Read(k.Item1, k.Item2, k.Item3));
    }

    /// <summary>
    ///     Returns whom <paramref name="patch"/>, which another mod puts on what a creature has, can change
    ///     from there. One that changes the code itself can reach anyone.
    /// </summary>
    public static Reach Of(MethodInfo? patch)
    {
        return patch is null ? Reach.All : patches.GetOrAdd(patch, Read);
    }

    /// <summary>
    ///     Forgets what rests on which mods are there.
    /// </summary>
    public static void Forget()
    {
        known.Clear();
        patches.Clear();
    }

    private static Reach Read(MethodInfo patch)
    {
        EffectReach reach = new(new Stub(patch.DeclaringType!), new Stub(typeof(Creature)));
        return OtherMods.ActsBeyond(patch, IsNoted) ? Reach.All : reach.found;

        bool IsNoted(MethodBase called)
        {
            bool changes = Changes(called)
                || (called.DeclaringType == typeof(PowerModel) && called.Name == nameof(PowerModel.SetAmount));
            if (changes)
                reach.Note(called);

            return changes;
        }
    }

    private static Reach Read(Type type, IReadOnlyCollection<string> hooks, bool patched)
    {
        // Others, such as a monster, don't say whose they are in a way that this knows.
        if (!holdersKnown.Any(type.IsAssignableTo))
            return Reach.All;

        Stub creature = new(typeof(Creature));
        Stub player = new(typeof(Player));
        Stub model = new(type);
        Trace held = Trace
            .Empty.With(model, "_owner", type.IsAssignableTo(typeof(PowerModel)) ? creature : player)
            .With(creature, "<Player>k__BackingField", player)
            .With(player, "<Creature>k__BackingField", creature);
        EffectReach reach = new(model, creature) { countsPatches = patched };

        // An orb and a card have hooks that no other model has.
        foreach (MethodInfo method in OverrideFinder.OverridesIn(type, hooks, typeof(AbstractModel).Assembly))
        {
            bool tells = method.GetParameters().Any(p => p.ParameterType == typeof(Player));
            // A hook about one player is about the one who has the model, or about another.
            IEnumerable<Stub?> players = tells ? [player, new Stub(typeof(Player))] : [null];
            // What the code does with a number of things that nobody knows can't be followed to its end.
            if (players.Any(told => ModelCode.Follow(
                        new CodeTracer(reach),
                        method,
                        [
                            model,
                            .. method
                                .GetParameters()
                                .Select(p => p.ParameterType == typeof(Player) ? told : CodeTracer.Unknown),
                        ],
                        held
                    ) is null
                ))
                reach.Search(method);
        }

        return reach.found;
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
        {
            NotePatches(method);
            return new Call(CodeTracer.Unknown);
        }

        if (ItsOwn(method, arguments) is
                { } own
            && at.Follow(own, [model, .. own.GetParameters().Select(_ => CodeTracer.Unknown)]) is not null)
            return new Call(CodeTracer.Unknown);

        ParameterInfo? target = Array.Find(
            method.GetParameters(),
            p => p.Name is "target" or "targets" or "creature" or "creatures"
        );
        // A power that counts itself down only changes its holder.
        if (target is null
                ? method.Name != nameof(PowerCmd.ModifyAmount) || !arguments.Contains(model)
                : !Equals(arguments[target.Position], owner))
            Note(method);
        else
            found |= new Reach(true, false, false, method.Name == nameof(CreatureCmd.GainBlock));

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

    /// <summary>
    ///     Returns an empty list, because nothing here goes by what a method writes. The trace goes on
    ///     without a method that it can't follow, so this looks for what that one may change when it is a
    ///     mod's. In the game's own models, such as Poison, what the trace saw on the way is enough.
    /// </summary>
    public IReadOnlyCollection<FieldInfo> NotesOf(MethodBase method)
    {
        if (model.Type!.Assembly != typeof(AbstractModel).Assembly && IsOwn(method) && searched.Add(method))
            Search(method);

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
        bool helps = helping.Contains(method.Name);
        // A power can be good or bad for whoever gets it.
        found |= new Reach(
            true,
            !helps,
            helps || method.DeclaringType == typeof(PowerCmd),
            method.Name == nameof(CreatureCmd.GainBlock)
        );
    }

    private void NotePatches(MethodBase method)
    {
        if (!countsPatches)
            return;

        foreach (MethodInfo? patch in OtherMods.On(method))
            found |= Of(patch);
    }

    /// <summary>
    ///     Counts every command that <paramref name="method"/> leads to in its own code, or in that of its
    ///     mod, as one that may change another creature. What nobody can follow may reach anyone.
    /// </summary>
    private void Search(MethodBase method)
    {
        bool isLost = CodeSearch.Reaches(
            method,
            200,
            (_, code) =>
            {
                // The code here shows what a delegate does only when it makes that delegate itself.
                bool makesDelegates = code.Any(i => i.Op == OpCodes.Ldftn);
                foreach (MethodBase called in CodeSearch.CallsIn(code))
                {
                    if (CodeSearch.IsReflection(called) || (!makesDelegates && CodeSearch.RunsDelegate(called)))
                        return true;

                    if (!Changes(called))
                    {
                        if (called.DeclaringType?.Namespace == typeof(CreatureCmd).Namespace)
                            NotePatches(called);
                    }
                    else
                        Note(called);
                }

                return false;
            },
            called => IsOwn(called) ? [OverrideFinder.VersionIn(model.Type!, called)] : []
        );
        if (isLost)
            found = Reach.All;
    }

    /// <summary>
    ///     Whether <paramref name="method"/> is the model's own code, or belongs to the mod that adds the
    ///     model.
    /// </summary>
    private bool IsOwn(MethodBase method)
    {
        Type type = model.Type!;
        return method.DeclaringType is
            { } declarer
            && (declarer == type
                || declarer.DeclaringType == type
                || (declarer.Assembly == type.Assembly && type.Assembly != typeof(AbstractModel).Assembly));
    }
}
