using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;

using CoreHpLossPhase = VanillaPlusUI.Core.Damage.HpLossPhase;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Supplies the game's own damage modifiers and redirects. While every creature's powers and life
///     match the start of the round, it calls the game's dispatchers. Once the forecast has changed a
///     power, such as spending a Buffer stack, or killed a creature, it runs the forecast's listener
///     lists through <see cref="ListenerDispatch"/>.
/// </summary>
/// <remarks>
///     Every damage, HP-loss, and redirect listener in the base game only reads. Listeners from other
///     mods can't be checked from here, but the game calls the same methods to preview intents and
///     cards, so each mod already has to keep them free of side effects. Listeners that look a power
///     up, such as Tracking checking for Weak, see the live powers. The game passes its BeforeWuppy
///     phase through the same HP-loss method, which runs no listeners for it.
/// </remarks>
internal sealed class GameDamageStages : IDamageStages
{
    private readonly ICombatState combat;
    private readonly LedgerListeners ledgerListeners;
    private readonly CreatureMap map;
    private readonly IRunState run;

    public GameDamageStages(IRunState run, ICombatState combat, CreatureMap map, LedgerListeners listeners)
    {
        this.run = run;
        this.combat = combat;
        this.map = map;
        ledgerListeners = listeners;
    }

    public decimal ModifyDamage(DamageRequest request, Ledger ledger)
    {
        Creature target = map[request.Target];
        ValueProp props = Props(request.Flags);
        return ledgerListeners.For(ledger) is
            { } listeners
            ? ListenerDispatch.ModifyDamage(listeners.Run, target, Dealer(request), request.Amount, props)
            : Hook.ModifyDamage(
                run,
                combat,
                target,
                Dealer(request),
                request.Amount,
                props,
                null,
                null,
                ModifyDamageHookType.All,
                CardPreviewMode.None,
                out _
            );
    }

    public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger)
    {
        Creature target = map[request.Target];
        ValueProp props = Props(request.Flags);
        Creature? shield = ledgerListeners.For(ledger) is
            { } listeners
            ? ListenerDispatch.RedirectBeforeBlock(listeners.Combat, target, amount, props, Dealer(request))
            : Hook.ModifyPreBlockDamageTarget(combat, target, amount, props, Dealer(request));
        return Known(shield, ledger);
    }

    public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
    {
        Creature target = map[request.Target];
        ValueProp props = Props(request.Flags);
        Creature receiver = ledgerListeners.For(ledger) is
            { } listeners
            ? ListenerDispatch.RedirectUnblocked(listeners.Combat, target, amount, props, Dealer(request))
            : Hook.ModifyUnblockedDamageTarget(combat, target, amount, props, Dealer(request));
        return Known(receiver, ledger) ?? request.Target;
    }

    public decimal ModifyHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        CoreHpLossPhase phase,
        Ledger ledger,
        out IReadOnlyList<PowerRef> modifiers
    )
    {
        Creature target = map[receiver];
        ValueProp props = Props(request.Flags);
        List<AbstractModel> changed = new();
        decimal result;

        if (ledgerListeners.For(ledger) is
            { } listeners)
        {
            result = ListenerDispatch.ModifyHpLost(
                listeners.Run,
                target,
                amount,
                props,
                Dealer(request),
                DamagePreviewTiming.Immediate,
                Phase(phase),
                changed
            );
        }
        else
        {
            result = Hook.ModifyHpLost(
                run,
                combat,
                target,
                amount,
                props,
                Dealer(request),
                null,
                DamagePreviewTiming.Immediate,
                Phase(phase),
                out IEnumerable<AbstractModel> gameChanged
            );
            changed.AddRange(gameChanged);
        }

        List<PowerRef> spenders = new();

        foreach (PowerModel power in changed.OfType<PowerModel>())
        {
            if (CreatureMap.TryIdOf(LedgerListeners.OwnerOf(power)) is
                { } owner)
                spenders.Add(new PowerRef(owner, PowerKeys.Of(power)));
        }

        modifiers = spenders;
        return result;
    }

    /// <summary>
    ///     Returns a creature's identifier, or <see langword="null"/> when the forecast doesn't hold it. A
    ///     summon can arrive while a forecast is in progress, just before the next one starts.
    /// </summary>
    private static CreatureId? Known(Creature? creature, Ledger ledger)
    {
        return CreatureMap.TryIdOf(creature) is
                { } id
            && ledger.Contains(id)
                ? id
                : null;
    }

    private Creature? Dealer(DamageRequest request)
    {
        return request.Dealer is
            { } dealer
            ? map[dealer]
            : null;
    }

    private static ValueProp Props(DamageFlags flags)
    {
        ValueProp props = default;
        if (flags.HasFlag(DamageFlags.Unblockable))
            props |= ValueProp.Unblockable;

        if (flags.HasFlag(DamageFlags.Unpowered))
            props |= ValueProp.Unpowered;

        if (flags.HasFlag(DamageFlags.Move))
            props |= ValueProp.Move;

        return props;
    }

    private static HpLossHookPhase Phase(CoreHpLossPhase phase)
    {
        return phase switch
        {
            CoreHpLossPhase.BeforePreBlockRedirect => HpLossHookPhase.BeforeWuppy,
            CoreHpLossPhase.BeforeUnblockedRedirect => HpLossHookPhase.BeforeOsty,
            _ => HpLossHookPhase.AfterOsty,
        };
    }
}
