using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Damage;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     One call to a command of the game, with what the code gave it by name.
/// </summary>
internal sealed class Command
{
    private readonly Dictionary<string, object?> named;

    /// <summary>
    ///     What the command was given under <paramref name="name"/>.
    /// </summary>
    public object? this[string name] => named.GetValueOrDefault(name);

    /// <summary>The name of the command's method.</summary>
    public string Name { get; }

    /// <summary>
    ///     The amount of damage, block, or anything else, or <see langword="null"/> when it isn't known. It
    ///     can come from a model's own variable, or from one that the code makes for this command.
    /// </summary>
    public decimal? Amount { get; }

    /// <summary>
    ///     How modifiers treat the amount, or <see langword="null"/> when that isn't known.
    /// </summary>
    public DamageFlags? Flags { get; }

    /// <summary>
    ///     Whom the command names, or an empty list when that isn't known.
    /// </summary>
    public IReadOnlyList<CardTarget> Targets { get; }

    /// <summary>
    ///     Reads the call of <paramref name="method"/> with <paramref name="arguments"/>.
    /// </summary>
    public Command(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        ParameterInfo[] parameters = method.GetParameters();
        int self = arguments.Count - parameters.Length;
        named = parameters.ToDictionary(p => p.Name!, p => arguments[p.Position + self]);
        Name = method.Name;
        Targets = TargetsOf(this["target"] ?? this["targets"] ?? this["creature"] ?? this["creatures"]);

        object? var = this["blockVar"] ?? this["damageVar"];
        Type? kind = var is Stub made ? made.Type : var?.GetType();
        bool isVar = kind?.IsAssignableTo(typeof(DynamicVar)) == true;
        Amount = Whole(isVar ? Ask("BaseValue") : this["amount"] ?? this["offset"]);
        Flags = FlagsOf(isVar ? Ask("Props") : this["props"]);

        return;

        object? Ask(string property)
        {
            return kind!.GetProperty(property)?.GetMethod is
                { } getter
                ? at.Follow(getter, [var])?.Result
                : null;
        }
    }

    /// <summary>
    ///     Whether the command has a parameter called <paramref name="name"/>.
    /// </summary>
    public bool Has(string name)
    {
        return named.ContainsKey(name);
    }

    /// <summary>
    ///     Returns whom <paramref name="target"/> is, a creature or a group of them.
    /// </summary>
    public static CardTarget TargetOf(object target)
    {
        return target as CardTarget ?? CreatureMap.IdOf((Creature)target);
    }

    /// <summary>
    ///     Returns <paramref name="amount"/> when it is a known whole number, and <see langword="null"/>
    ///     otherwise.
    /// </summary>
    public static decimal? Whole(object? amount)
    {
        decimal? value = amount switch
        {
            int number => number,
            decimal exact => exact,
            _ => null,
        };

        // The game cuts fractions at more than one place, and the code doesn't say which applies here.
        return value is
                { } found
            && decimal.IsInteger(found)
                ? found
                : null;
    }

    /// <summary>
    ///     Returns the flags for the game's <paramref name="props"/>, or <see langword="null"/> when they
    ///     aren't known or hold one the forecast doesn't know.
    /// </summary>
    public static DamageFlags? FlagsOf(object? props)
    {
        // The last two only say how the hit looks, and which targets the card's text shows a number for.
        const ValueProp KNOWN = ValueProp.Unblockable
            | ValueProp.Unpowered
            | ValueProp.Move
            | ValueProp.SkipHurtAnim
            | ValueProp.IsAoe;

        return props is int number && ((ValueProp)number & ~KNOWN) == 0
            ? GameDamageStages.Flags((ValueProp)number)
            : null;
    }

    private static IReadOnlyList<CardTarget> TargetsOf(object? targets)
    {
        return targets switch
        {
            Creature or CardTarget => [TargetOf(targets)],
            object?[] many when many.All(m => m is Creature) => many.Select(m => TargetOf(m!)).ToList(),
            IEnumerable<Creature> many => many.Select(TargetOf).ToList(),
            _ => [],
        };
    }
}
