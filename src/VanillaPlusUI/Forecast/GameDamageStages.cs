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
using VanillaPlusUI.Overlay;
using CoreHpLossPhase = VanillaPlusUI.Core.Damage.HpLossPhase;

namespace VanillaPlusUI.Forecast
{
    /// <summary>
    /// Supplies the game's own damage modifiers and redirects through its hooks.
    /// </summary>
    /// <remarks>
    /// Every damage, HP-loss, and redirect listener in the base game only reads, and vanilla's own previews call
    /// the same hooks at their own rate. Listeners from other mods can't be checked from here.
    /// Each call runs inside a power overlay frame, so the hooks see the forecast's power amounts, such as a
    /// Buffer stack already spent, when the overlay is on. Listeners that look a power up by type, such as
    /// Tracking checking for Weak, still see the live powers.
    /// The game passes its BeforeWuppy phase through the same hook, which runs no listeners for it.
    /// </remarks>
    internal sealed class GameDamageStages : IDamageStages
    {
        private readonly IRunState _run;
        private readonly ICombatState _combat;
        private readonly CreatureMap _map;
        private readonly OverlayFrame _overlay;

        public GameDamageStages(IRunState run, ICombatState combat, CreatureMap map, OverlayFrame overlay)
        {
            _run = run;
            _combat = combat;
            _map = map;
            _overlay = overlay;
        }

        public decimal ModifyDamage(DamageRequest request, Ledger ledger)
        {
            using PowerOverlay.Scope scope = _overlay.Enter(ledger);
            return Hook.ModifyDamage(_run, _combat, _map[request.Target], Dealer(request), request.Amount, Props(request.Flags), null, null, ModifyDamageHookType.All, CardPreviewMode.None, out _);
        }

        public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger)
        {
            using PowerOverlay.Scope scope = _overlay.Enter(ledger);
            return Hook.ModifyPreBlockDamageTarget(_combat, _map[request.Target], amount, Props(request.Flags), Dealer(request)) is { } shield
                ? CreatureMap.IdOf(shield)
                : null;
        }

        public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
        {
            using PowerOverlay.Scope scope = _overlay.Enter(ledger);
            return CreatureMap.IdOf(Hook.ModifyUnblockedDamageTarget(_combat, _map[request.Target], amount, Props(request.Flags), Dealer(request)));
        }

        public decimal ModifyHpLost(DamageRequest request, CreatureId receiver, decimal amount, CoreHpLossPhase phase, Ledger ledger, out IReadOnlyList<PowerRef> modifiers)
        {
            using PowerOverlay.Scope scope = _overlay.Enter(ledger);
            decimal result = Hook.ModifyHpLost(_run, _combat, _map[receiver], amount, Props(request.Flags), Dealer(request), null, DamagePreviewTiming.Immediate, Phase(phase), out IEnumerable<AbstractModel> changedBy);
            modifiers = changedBy.OfType<PowerModel>()
                .Where(p => CreatureMap.TryIdOf(p.Owner) is not null)
                .Select(p => new PowerRef(CreatureMap.IdOf(p.Owner), PowerKeys.Of(p)))
                .ToList();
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
