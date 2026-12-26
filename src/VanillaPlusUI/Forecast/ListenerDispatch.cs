using System;
using System.Collections.Generic;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Runs a listener list through the game's damage, HP-loss, and redirect methods in the game's
///     order, for a list the forecast built in place of the game's own.
/// </summary>
/// <remarks>
///     The order matches the game's dispatchers: additive damage, then multiplicative, then late
///     multiplicative, then the lowest cap, never below zero. HP loss runs the normal pass then the
///     late pass of each phase, and a listener counts as a modifier when it changes the whole-number
///     HP lost. A game update that changes this order needs the same change here.
/// </remarks>
internal static class ListenerDispatch
{
    /// <summary>
    ///     Whether <paramref name="listener"/> is one of the game's own. The game's previews never call
    ///     the methods outside the damage calculation, so another mod's version of one may do more than
    ///     read, and the forecast leaves it alone.
    /// </summary>
    public static bool IsFromGame(AbstractModel listener)
    {
        return listener.GetType().Assembly == typeof(AbstractModel).Assembly;
    }

    public static decimal ModifyDamage(
        IReadOnlyList<AbstractModel> listeners,
        Creature target,
        Creature? dealer,
        decimal amount,
        ValueProp props
    )
    {
        foreach (AbstractModel listener in listeners)
            amount += listener.ModifyDamageAdditive(target, amount, props, dealer, null, null);

        foreach (AbstractModel listener in listeners)
            amount *= listener.ModifyDamageMultiplicative(target, amount, props, dealer, null, null);

        foreach (AbstractModel listener in listeners)
            amount *= listener.ModifyDamageMultiplicativeLate(target, amount, props, dealer, null, null);

        foreach (AbstractModel listener in listeners)
        {
            decimal cap = listener.ModifyDamageCap(target, props, dealer, null, null);
            if (amount > cap)
                amount = cap;
        }

        return Math.Max(0m, amount);
    }

    public static decimal ModifyHpLost(
        IReadOnlyList<AbstractModel> listeners,
        Creature target,
        decimal amount,
        ValueProp props,
        Creature? dealer,
        DamagePreviewTiming timing,
        HpLossHookPhase phase,
        List<AbstractModel> modifiers
    )
    {
        if (phase.HasFlag(HpLossHookPhase.BeforeOsty))
        {
            amount = Pass(
                listeners,
                amount,
                modifiers,
                (l, a) => l.ModifyHpLostBeforeOsty(target, a, props, dealer, null, timing)
            );
            amount = Pass(
                listeners,
                amount,
                modifiers,
                (l, a) => l.ModifyHpLostBeforeOstyLate(target, a, props, dealer, null, timing)
            );
        }

        if (phase.HasFlag(HpLossHookPhase.AfterOsty))
        {
            amount = Pass(
                listeners,
                amount,
                modifiers,
                (l, a) => l.ModifyHpLostAfterOsty(target, a, props, dealer, null, timing)
            );
            amount = Pass(
                listeners,
                amount,
                modifiers,
                (l, a) => l.ModifyHpLostAfterOstyLate(target, a, props, dealer, null, timing)
            );
        }

        return amount;
    }

    public static Creature? RedirectBeforeBlock(
        IReadOnlyList<AbstractModel> listeners,
        Creature target,
        decimal amount,
        ValueProp props,
        Creature? dealer
    )
    {
        Creature? shield = null;
        foreach (AbstractModel listener in listeners)
            shield = listener.ModifyPreBlockDamageTarget(target, shield, amount, props, dealer);

        return shield;
    }

    public static Creature RedirectUnblocked(
        IReadOnlyList<AbstractModel> listeners,
        Creature target,
        decimal amount,
        ValueProp props,
        Creature? dealer
    )
    {
        foreach (AbstractModel listener in listeners)
            target = listener.ModifyUnblockedDamageTarget(target, amount, props, dealer);

        return target;
    }

    private static decimal Pass(
        IReadOnlyList<AbstractModel> listeners,
        decimal amount,
        List<AbstractModel> modifiers,
        Func<AbstractModel, decimal, decimal> modify
    )
    {
        foreach (AbstractModel listener in listeners)
        {
            decimal before = amount;
            amount = modify(listener, amount);
            if (decimal.Truncate(before) != decimal.Truncate(amount))
                modifiers.Add(listener);
        }

        return amount;
    }
}
