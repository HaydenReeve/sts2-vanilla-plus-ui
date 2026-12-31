using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Reads the code of everything in a fight on a background thread, before a forecast needs it. The
///     first read of one type can take longer than a frame, and every later one takes next to nothing.
/// </summary>
/// <remarks>
///     The background thread gets types alone, never the models of the fight, and only fills caches
///     that any thread may use.
/// </remarks>
internal static class ModelReader
{
    private const BindingFlags DECLARED = BindingFlags.Instance
        | BindingFlags.Static
        | BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.DeclaredOnly;

    private static readonly ReadAhead<Type> types = new(t => StaticFields.InBackground(() => Read(t, [])));

    /// <summary>
    ///     Whether the code of everything in the fight has been read. What hasn't is read in the
    ///     background, and the caller asks again on a later frame.
    /// </summary>
    public static bool KnowsFight()
    {
        StaticFields.SetUp();
        RunState? run = RunManager.Instance.DebugOnlyGetState();
        return run?.Players.Select(p => p.Creature.CombatState).FirstOrDefault(c => c is not null) is not
                { } combat
            || types.Has(run.IterateHookListeners(combat).Select(l => l.GetType()).ToList());
    }

    /// <summary>
    ///     Reads everything again when it is next asked for.
    /// </summary>
    public static void Forget()
    {
        types.Forget();
    }

    /// <summary>
    ///     Reads a model of <paramref name="type"/> in every way a forecast does, and then the powers and
    ///     orbs its code names, because it can bring those into the fight. <paramref name="read"/> holds
    ///     the types that led here.
    /// </summary>
    private static void Read(Type type, HashSet<Type> read)
    {
        if (!read.Add(type))
            return;

        ModelCode.ReadAhead(type);
        UnreadEffects.ReadAhead(type);
        ReactionReader.ReadAhead(type);
        DeathReader.ReadAhead(type);

        List<MethodInfo> plays = PlaysOf(type).ToList();
        foreach (MethodInfo play in plays)
            ModelCode.FollowBlind(play, type);

        IEnumerable<Type> named = plays
            .Concat(ModelCode.ReactionsOf(type).Values)
            .SelectMany(m => Instruction.Read(m))
            .Select(i => i.Operand)
            .OfType<MethodInfo>()
            .Where(m => m.IsGenericMethod)
            .SelectMany(m => m.GetGenericArguments())
            .Where(t => !t.IsAbstract && (t.IsAssignableTo(typeof(PowerModel)) || t.IsAssignableTo(typeof(OrbModel))));

        foreach (Type other in named)
            Read(other, read);
    }

    /// <summary>
    ///     Returns the code that runs when a card is played, or when a monster takes one of its moves.
    /// </summary>
    private static IEnumerable<MethodInfo> PlaysOf(Type type)
    {
        for (Type? at = type; at is not null && at != typeof(AbstractModel); at = at.BaseType)
        {
            foreach (MethodInfo method in at.GetMethods(DECLARED))
            {
                if (method.ReturnType == typeof(Task)
                    && !method.IsAbstract
                    && (method.Name == "OnPlay" || TakesTargets(method)))
                    yield return method;
            }
        }

        static bool TakesTargets(MethodInfo method)
        {
            return method.GetParameters() is [var only] && only.ParameterType == typeof(IReadOnlyList<Creature>);
        }
    }

    /// <summary>
    ///     Starts to compile the forecast's own code in the background, which .NET otherwise does the
    ///     first time each method runs.
    /// </summary>
    public static void CompileAhead()
    {
        _ = Task.Run(() => ModEntry.Failsafe.Attempt(Compile));
    }

    private static void Compile()
    {
        foreach (Type type in typeof(ForecastRun).Assembly.GetTypes().Concat(typeof(ModelReader).Assembly.GetTypes()))
        {
            if (type.ContainsGenericParameters)
                continue;

            foreach (MethodBase method in type.GetMethods(DECLARED).Concat<MethodBase>(type.GetConstructors(DECLARED)))
            {
                if (!method.IsAbstract && !method.ContainsGenericParameters)
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
            }
        }
    }
}
