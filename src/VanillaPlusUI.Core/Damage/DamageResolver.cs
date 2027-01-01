using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;

namespace VanillaPlusUI.Core.Damage;

/// <summary>
///     Resolves one hit against a ledger in the game's order: modifiers, a redirect ahead of block,
///     block, a redirect of the unblocked damage, then HP loss. The game supplies the modifiers; this
///     class owns the arithmetic.
/// </summary>
public sealed class DamageResolver
{
    private readonly IDamageStages stages;

    /// <summary>
    ///     Creates a resolver over the game's damage stages.
    /// </summary>
    public DamageResolver(IDamageStages stages)
    {
        this.stages = stages;
    }

    /// <summary>
    ///     Returns what the hit comes to, before block takes any of it.
    /// </summary>
    public decimal AmountOf(DamageRequest request, Ledger ledger)
    {
        return stages.ModifyDamage(request, ledger);
    }

    /// <summary>
    ///     Applies the hit, adds the events it caused to <paramref name="events"/> in order, and returns
    ///     the new ledger. A dead creature takes the hit as if it still stood, and the hit changes only
    ///     its block and its aftermath. <paramref name="amount"/> is what the hit came to before something
    ///     answered it, if anything did.
    /// </summary>
    public Ledger Resolve(Ledger ledger, DamageRequest request, List<LedgerEvent> events, decimal? amount = null)
    {
        CreatureState target = ledger[request.Target];

        if (!target.IsAlive)
        {
            Ledger standing = ledger.WithStanding(target.Id, int.MaxValue);
            Ledger after = Resolve(standing, request, events, amount);

            foreach (CreatureState fallen in ledger.Creatures.Where(c => !c.IsAlive))
            {
                CreatureState struck = after[fallen.Id];
                ledger = ledger.With(
                    (fallen with { Block = struck.Block }).WithAftermath(standing[fallen.Id].Hp - struck.Hp)
                );
            }

            return ledger;
        }

        // The game reads every stage against the state before the hit, then applies the results. It answers for
        // the target first, then for whoever stood in for it.
        Ledger before = ledger;
        List<LedgerEvent> redirected = [];
        decimal remaining = amount ?? AmountOf(request, before);

        if (stages.RedirectBeforeBlock(request, remaining, before) is
            { } shield)
        {
            decimal shieldLoss = stages.ModifyHpLost(
                request,
                request.Target,
                remaining,
                HpLossPhase.BeforePreBlockRedirect,
                before,
                out _
            );
            (ledger, remaining) = LoseHp(ledger, shield, shieldLoss, request.Source, redirected);
        }

        CreatureId blockHolder = target.OwnerId ?? target.Id;
        int block = ledger[blockHolder].Block;
        decimal blocked = request.Flags.HasFlag(DamageFlags.Unblockable) ? 0m : Math.Min(block, remaining);

        if ((int)blocked > 0)
            ledger = ledger.With(ledger[blockHolder] with { Block = block - (int)blocked });

        bool meetsBlock = blocked > 0m || (target.Block > 0 && !request.Flags.HasFlag(DamageFlags.Unblockable));
        remaining -= blocked;
        decimal unblocked = stages.ModifyHpLost(
            request,
            request.Target,
            remaining,
            HpLossPhase.BeforeUnblockedRedirect,
            before,
            out _
        );
        CreatureId receiver = stages.RedirectUnblocked(request, unblocked, before);
        unblocked = stages.ModifyHpLost(
            request,
            receiver,
            unblocked,
            HpLossPhase.AfterUnblockedRedirect,
            before,
            out IReadOnlyList<PowerRef> modifiers
        );
        (ledger, decimal overkill) = LoseHp(
            ledger,
            receiver,
            unblocked,
            request.Source,
            receiver == request.Target ? events : redirected
        );

        if (receiver != request.Target)
        {
            decimal spill = stages.ModifyHpLost(
                request,
                request.Target,
                overkill,
                HpLossPhase.AfterUnblockedRedirect,
                before,
                out IReadOnlyList<PowerRef> spillModifiers
            );
            (ledger, overkill) = LoseHp(ledger, request.Target, spill, request.Source, events);
            modifiers = [.. modifiers, .. spillModifiers];
        }

        if (overkill > 0m)
            ledger = ledger.With(ledger[request.Target].WithAftermath((int)overkill));

        // The game tells these powers they changed the hit once its damage has applied.
        events.AddRange(modifiers.Select(m => new HpLossModified(m.Owner, m.PowerId)));
        int lost = target.Hp - ledger[target.Id].Hp;
        events.Add(
            new HitLanded(target.Id, request.Dealer, request.Flags, (int)blocked, lost)
            {
                Source = request.Source, WasBlocked = meetsBlock && (int)unblocked == 0,
                IsAnsweredAhead = amount is not null,
            }
        );
        events.AddRange(redirected);
        return ledger;
    }

    /// <summary>
    ///     Removes whole HP points, never below zero, and returns the damage left over as overkill.
    /// </summary>
    internal static (Ledger Ledger, decimal Overkill) LoseHp(
        Ledger ledger,
        CreatureId id,
        decimal amount,
        string? source,
        List<LedgerEvent> events,
        bool forced = false
    )
    {
        CreatureState creature = ledger[id];
        int lost = (int)Math.Clamp(amount, 0m, creature.Hp);

        if (lost > 0)
        {
            ledger = ledger.With(creature.WithHpLost(lost, source));
            events.Add(new HpLost(id, lost));
        }

        if (creature.IsAlive && amount >= creature.Hp)
            events.Add(new Died(id, forced));

        return (ledger, Math.Max(Math.Floor(amount) - creature.Hp, 0m));
    }
}
