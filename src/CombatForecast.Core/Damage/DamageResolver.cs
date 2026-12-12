using System;
using System.Collections.Generic;
using CombatForecast.Core.Ledgers;

namespace CombatForecast.Core.Damage
{
    /// <summary>
    /// Resolves one hit against a ledger in the game's order: modifiers, a redirect ahead of block, block,
    /// a redirect of the unblocked damage, then HP loss. The game supplies the modifiers; this class owns the arithmetic.
    /// </summary>
    public sealed class DamageResolver
    {
        private readonly IDamageStages _stages;

        /// <summary>Creates a resolver over the game's damage stages.</summary>
        public DamageResolver(IDamageStages stages)
        {
            _stages = stages;
        }

        /// <summary>Applies the hit and returns the new ledger with the events it caused, in order.</summary>
        public (Ledger Ledger, IReadOnlyList<LedgerEvent> Events) Resolve(Ledger ledger, DamageRequest request)
        {
            var events = new List<LedgerEvent>();
            Ledger before = ledger;
            CreatureState target = ledger[request.Target];
            if (!target.IsAlive)
            {
                return (ledger, events);
            }

            decimal remaining = _stages.ModifyDamage(request, before);

            CreatureId? shield = _stages.RedirectBeforeBlock(request, remaining, before);
            if (shield is { } shieldId)
            {
                decimal shieldLoss = _stages.ModifyHpLost(request, request.Target, remaining, HpLossPhase.BeforePreBlockRedirect, before);
                (ledger, remaining) = LoseHp(ledger, shieldId, shieldLoss, request.Dealer, events);
            }

            CreatureId blockHolder = target.OwnerId ?? target.Id;
            int block = ledger[blockHolder].Block;
            decimal blocked = request.Flags.HasFlag(DamageFlags.Unblockable) ? 0m : Math.Min(block, remaining);
            if (blocked > 0m)
            {
                ledger = ledger.With(ledger[blockHolder] with { Block = block - (int)blocked });
                events.Add(new BlockLost(blockHolder, (int)blocked));
            }

            remaining -= blocked;
            decimal unblocked = _stages.ModifyHpLost(request, request.Target, remaining, HpLossPhase.BeforeUnblockedRedirect, before);
            CreatureId receiver = _stages.RedirectUnblocked(request, unblocked, before);
            unblocked = _stages.ModifyHpLost(request, receiver, unblocked, HpLossPhase.AfterUnblockedRedirect, before);
            (ledger, decimal overkill) = LoseHp(ledger, receiver, unblocked, request.Dealer, events);

            if (receiver != request.Target)
            {
                decimal spill = _stages.ModifyHpLost(request, request.Target, overkill, HpLossPhase.AfterUnblockedRedirect, before);
                if (spill > 0m)
                {
                    (ledger, _) = LoseHp(ledger, request.Target, spill, request.Dealer, events);
                }
            }

            return (ledger, events);
        }

        /// <summary>Removes HP the way the game does: whole points, never below zero, with any excess returned as overkill.</summary>
        internal static (Ledger Ledger, decimal Overkill) LoseHp(Ledger ledger, CreatureId id, decimal amount, CreatureId? dealer, List<LedgerEvent> events)
        {
            CreatureState creature = ledger[id];
            int hp = creature.Hp;
            int loss = (int)Math.Clamp(amount, 0m, 999_999_999m);
            int after = Math.Max(hp - loss, 0);
            bool killed = hp > 0 && amount >= hp;
            if (hp - after > 0)
            {
                ledger = ledger.With(creature with { Hp = after });
                events.Add(new HpLost(id, hp - after, dealer));
            }

            if (killed)
            {
                events.Add(new Died(id));
            }

            return (ledger, killed ? Math.Max(loss - hp, 0) : 0m);
        }
    }
}
