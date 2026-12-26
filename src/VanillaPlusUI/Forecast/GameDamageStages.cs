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

namespace VanillaPlusUI.Forecast
{
    /// <summary>
    /// Supplies the game's own damage modifiers and redirects. While every creature's powers and life match the
    /// start of the round, it calls the game's dispatchers. Once the forecast has changed a power, such as spending
    /// a Buffer stack, or killed a creature, it runs the forecast's listener lists through <see cref="ListenerDispatch"/>.
    /// </summary>
    /// <remarks>
    /// Every damage, HP-loss, and redirect listener in the base game only reads, and vanilla's own previews call
    /// the same methods at their own rate. Listeners from other mods can't be checked from here. Listeners that
    /// look a power up, such as Tracking checking for Weak, see the live powers. The game passes its BeforeWuppy
    /// phase through the same HP-loss method, which runs no listeners for it.
    /// </remarks>
    internal sealed class GameDamageStages : IDamageStages
    {
        private readonly IRunState _run;
        private readonly ICombatState _combat;
        private readonly CreatureMap _map;
        private readonly LedgerListeners _listeners;

        public GameDamageStages(IRunState run, ICombatState combat, CreatureMap map, LedgerListeners listeners)
        {
            _run = run;
            _combat = combat;
            _map = map;
            _listeners = listeners;
        }

        public decimal ModifyDamage(DamageRequest request, Ledger ledger)
        {
            Creature target = _map[request.Target];
            ValueProp props = Props(request.Flags);
            return _listeners.For(ledger) is { } listeners
                ? ListenerDispatch.ModifyDamage(listeners.Run, target, Dealer(request), request.Amount, props)
                : Hook.ModifyDamage(_run, _combat, target, Dealer(request), request.Amount, props, null, null, ModifyDamageHookType.All, CardPreviewMode.None, out _);
        }

        public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger)
        {
            Creature target = _map[request.Target];
            ValueProp props = Props(request.Flags);
            Creature? shield = _listeners.For(ledger) is { } listeners
                ? ListenerDispatch.RedirectBeforeBlock(listeners.Combat, target, amount, props, Dealer(request))
                : Hook.ModifyPreBlockDamageTarget(_combat, target, amount, props, Dealer(request));
            return shield is null ? null : CreatureMap.IdOf(shield);
        }

        public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
        {
            Creature target = _map[request.Target];
            ValueProp props = Props(request.Flags);
            return CreatureMap.IdOf(_listeners.For(ledger) is { } listeners
                ? ListenerDispatch.RedirectUnblocked(listeners.Combat, target, amount, props, Dealer(request))
                : Hook.ModifyUnblockedDamageTarget(_combat, target, amount, props, Dealer(request)));
        }

        public decimal ModifyHpLost(DamageRequest request, CreatureId receiver, decimal amount, CoreHpLossPhase phase, Ledger ledger, out IReadOnlyList<PowerRef> modifiers)
        {
            Creature target = _map[receiver];
            ValueProp props = Props(request.Flags);
            var changed = new List<AbstractModel>();
            decimal result;
            if (_listeners.For(ledger) is { } listeners)
            {
                result = ListenerDispatch.ModifyHpLost(listeners.Run, target, amount, props, Dealer(request), DamagePreviewTiming.Immediate, Phase(phase), changed);
            }
            else
            {
                result = Hook.ModifyHpLost(_run, _combat, target, amount, props, Dealer(request), null, DamagePreviewTiming.Immediate, Phase(phase), out IEnumerable<AbstractModel> gameChanged);
                changed.AddRange(gameChanged);
            }

            var spenders = new List<PowerRef>();
            foreach (PowerModel power in changed.OfType<PowerModel>())
            {
                if (CreatureMap.TryIdOf(LedgerListeners.OwnerOf(power)) is { } owner)
                {
                    spenders.Add(new PowerRef(owner, PowerKeys.Of(power)));
                }
            }

            modifiers = spenders;
            return result;
        }

        private Creature? Dealer(DamageRequest request) => request.Dealer is { } dealer ? _map[dealer] : null;

        private static ValueProp Props(DamageFlags flags)
        {
            ValueProp props = default;
            if (flags.HasFlag(DamageFlags.Unblockable))
            {
                props |= ValueProp.Unblockable;
            }

            if (flags.HasFlag(DamageFlags.Unpowered))
            {
                props |= ValueProp.Unpowered;
            }

            if (flags.HasFlag(DamageFlags.Move))
            {
                props |= ValueProp.Move;
            }

            return props;
        }

        private static HpLossHookPhase Phase(CoreHpLossPhase phase) => phase switch
        {
            CoreHpLossPhase.BeforePreBlockRedirect => HpLossHookPhase.BeforeWuppy,
            CoreHpLossPhase.BeforeUnblockedRedirect => HpLossHookPhase.BeforeOsty,
            _ => HpLossHookPhase.AfterOsty,
        };
    }
}
