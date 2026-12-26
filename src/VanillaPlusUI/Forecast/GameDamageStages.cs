using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;

using CoreHpLossPhase = VanillaPlusUI.Core.Damage.HpLossPhase;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Supplies the game's own damage modifiers and redirects, by calling the game's dispatchers with
///     the hook listeners <see cref="LedgerListeners"/> has for the ledger.
/// </summary>
/// <remarks>
///     Every damage, HP-loss, and redirect listener in the base game only reads. Listeners from other
///     mods can't be checked from here, but the game calls the same methods to preview intents and
///     cards, so each mod already has to keep them free of side effects. Listeners that look a power
///     up, such as Tracking checking for Weak, see the live powers. The game passes its BeforeWuppy
///     phase through the same HP-loss method, which runs no listeners for it. The same question over
///     the same listeners always gets the same answer, so <see cref="LedgerListeners"/> keeps each one,
///     however many branches and forecasts come to it.
/// </remarks>
internal sealed class GameDamageStages : IDamageStages
{
    private readonly CardModel? card;
    private readonly LedgerListeners ledgerListeners;
    private readonly CreatureMap map;

    /// <summary>
    ///     Creates the stages. <paramref name="card"/> is the card being previewed, which modifiers see on
    ///     the hits it deals.
    /// </summary>
    public GameDamageStages(CreatureMap map, LedgerListeners listeners, CardModel? card = null)
    {
        this.card = card;
        this.map = map;
        ledgerListeners = listeners;
    }

    /// <inheritdoc/>
    public decimal ModifyDamage(DamageRequest request, Ledger ledger)
    {
        HookStates states = ledgerListeners.ForDamage(ledger);
        if (!ledgerListeners.Damages.TryGetValue((request, Card(request), states), out decimal known))
            ledgerListeners.Damages[(request, Card(request), states)] = known = ModifyDamage(request, states, out _);

        return known;
    }

    /// <inheritdoc/>
    public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger)
    {
        Creature? shield = Hook.ModifyPreBlockDamageTarget(
            ledgerListeners.For(ledger).Combat,
            map[request.Target],
            amount,
            Props(request.Flags),
            Dealer(request)
        );
        return Known(shield, ledger);
    }

    /// <inheritdoc/>
    public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
    {
        Creature receiver = Hook.ModifyUnblockedDamageTarget(
            ledgerListeners.For(ledger).Combat,
            map[request.Target],
            amount,
            Props(request.Flags),
            Dealer(request)
        );
        return Known(receiver, ledger) ?? request.Target;
    }

    /// <inheritdoc/>
    public decimal ModifyHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        CoreHpLossPhase phase,
        Ledger ledger,
        out IReadOnlyList<PowerRef> modifiers
    )
    {
        HookStates states = ledgerListeners.For(ledger);

        if (!ledgerListeners.HpLosses.TryGetValue(
                (request, Card(request), receiver, amount, phase, states),
                out (decimal Result, IReadOnlyList<PowerRef> Spenders) known
            ))
        {
            known.Result = ModifyHpLost(
                request,
                receiver,
                amount,
                phase,
                states,
                out IEnumerable<AbstractModel> changed
            );
            known.Spenders = SpendersOf(changed);
            ledgerListeners.HpLosses[(request, Card(request), receiver, amount, phase, states)] = known;
        }

        modifiers = known.Spenders;
        return known.Result;
    }

    private static IReadOnlyList<PowerRef> SpendersOf(IEnumerable<AbstractModel> changed)
    {
        List<PowerRef> spenders = new();

        foreach (PowerModel power in changed.OfType<PowerModel>())
        {
            if (CreatureMap.TryIdOf(LedgerListeners.OwnerOf(power)) is
                { } owner)
                spenders.Add(new PowerRef(owner, PowerKeys.Of(power)));
        }

        return spenders;
    }

    /// <summary>
    ///     Runs the game's damage modifiers over the hook listeners of <paramref name="states"/>.
    /// </summary>
    public decimal ModifyDamage(DamageRequest request, HookStates states, out IEnumerable<AbstractModel> modifiers)
    {
        Creature target = map[request.Target];
        Creature? dealer = Dealer(request);
        return Hook.ModifyDamage(
            states.Run,
            states.Combat,
            states.Copies.GetValueOrDefault(target, target),
            dealer is null ? null : states.Copies.GetValueOrDefault(dealer, dealer),
            request.Amount,
            Props(request.Flags),
            Card(request),
            null,
            ModifyDamageHookType.All,
            CardPreviewMode.None,
            out modifiers
        );
    }

    /// <summary>
    ///     Returns the damage of one hit of <paramref name="step"/> before it has a target, as the game
    ///     writes it on the card. <paramref name="owner"/> plays the card.
    /// </summary>
    public int DamageWithoutTarget(CardDamage step, Creature owner, Ledger ledger)
    {
        HookStates states = ledgerListeners.For(ledger);
        return (int)Hook.ModifyDamage(
            states.Run,
            states.Combat,
            null,
            step.Dealer is
                { } dealer
                ? map[dealer]
                : owner,
            step.Amount,
            Props(step.Flags),
            card,
            null,
            ModifyDamageHookType.All,
            CardPreviewMode.Normal,
            out _
        );
    }

    /// <summary>
    ///     Runs the game's HP-loss modifiers over the hook listeners of <paramref name="states"/>.
    /// </summary>
    public decimal ModifyHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        CoreHpLossPhase phase,
        HookStates states,
        out IEnumerable<AbstractModel> modifiers
    )
    {
        return Hook.ModifyHpLost(
            states.Run,
            states.Combat,
            map[receiver],
            amount,
            Props(request.Flags),
            Dealer(request),
            Card(request),
            DamagePreviewTiming.Immediate,
            Phase(phase),
            out modifiers
        );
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

    /// <summary>
    ///     Returns the card that modifiers see on the hit <paramref name="request"/> asks for, if any.
    /// </summary>
    public CardModel? Card(DamageRequest request)
    {
        return request.Flags.HasFlag(DamageFlags.Card) ? card : null;
    }

    /// <summary>
    ///     Returns the forecast's own form of <paramref name="props"/>, without what only says how a hit
    ///     looks.
    /// </summary>
    internal static DamageFlags Flags(ValueProp props)
    {
        return (props.HasFlag(ValueProp.Unblockable) ? DamageFlags.Unblockable : DamageFlags.None)
            | (props.HasFlag(ValueProp.Unpowered) ? DamageFlags.Unpowered : DamageFlags.None)
            | (props.HasFlag(ValueProp.Move) ? DamageFlags.Move : DamageFlags.None);
    }

    /// <summary>
    ///     Returns the game's own form of <paramref name="flags"/>.
    /// </summary>
    internal static ValueProp Props(DamageFlags flags)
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
