using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     A small copy of how the game applies modifiers: every power on every creature listens, and each
///     kind of modifier walks the listeners once. None changes an unpowered hit. The redirects are
///     those of <see cref="FakeStages"/>.
/// </summary>
internal sealed class FakeGame : IDamageStages, IModifierReader
{
    public const string STRENGTH = "Strength";
    public const string VULNERABLE = "Vulnerable";
    public const string WEAK = "Weak";
    public const string SHELL = "Shell";
    public const string INTANGIBLE = "Intangible";
    public const string BUFFER = "Buffer";
    public const string SHADOWMELD = "Shadowmeld";

    private readonly decimal patch;
    private readonly FakeStages redirects = new();

    /// <summary>
    ///     Creates the game. Another mod's patch adds <paramref name="patch"/> to each hit, outside the
    ///     listeners.
    /// </summary>
    public FakeGame(decimal patch = 0m)
    {
        this.patch = patch;
    }

    public decimal ModifyDamage(DamageRequest request, Ledger ledger)
    {
        return Damage(request, Listeners(ledger)).Result;
    }

    public CreatureId? RedirectBeforeBlock(DamageRequest request, decimal amount, Ledger ledger)
    {
        return redirects.RedirectBeforeBlock(request, amount, ledger);
    }

    public CreatureId RedirectUnblocked(DamageRequest request, decimal amount, Ledger ledger)
    {
        return redirects.RedirectUnblocked(request, amount, ledger);
    }

    public decimal ModifyHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        HpLossPhase phase,
        Ledger ledger,
        out IReadOnlyList<PowerRef> modifiers
    )
    {
        (decimal result, int count) = HpLost(receiver, amount, phase, Listeners(ledger));
        modifiers = count > 0 ? [new PowerRef(receiver, BUFFER)] : [];
        return result;
    }

    public IReadOnlyList<Modifier> OfDamage(DamageRequest request, Ledger ledger)
    {
        return Trace(request.Amount, ledger, listeners => Damage(request, listeners));
    }

    public IReadOnlyList<Modifier> OfHpLost(
        DamageRequest request,
        CreatureId receiver,
        decimal amount,
        HpLossPhase phase,
        Ledger ledger
    )
    {
        return Trace(amount, ledger, listeners => HpLost(receiver, amount, phase, listeners));
    }

    public IReadOnlyList<Modifier> OfBlock(CreatureId target, decimal amount, Ledger ledger)
    {
        return Trace(
            amount,
            ledger,
            listeners => Walk(amount, listeners, (l, now) => l.Is(SHADOWMELD, target) ? now * 2m : now)
        );
    }

    private (decimal Result, int Count) Damage(DamageRequest request, IEnumerable<Listener> listeners)
    {
        if (request.Flags.HasFlag(DamageFlags.Unpowered))
            return (request.Amount, 0);

        // ReSharper disable PossibleMultipleEnumeration
        // The game walks its listeners once for each kind of modifier, and the trace counts on it.
        (decimal added, int adders) = Walk(
            request.Amount,
            listeners,
            (l, now) => l.Is(STRENGTH, request.Dealer) ? now + l.Amount :
                l.Is(SHELL, request.Target) ? now - l.Amount : now
        );
        (decimal scaled, int scalers) = Walk(
            added,
            listeners,
            (l, now) => l.Is(VULNERABLE, request.Target) ? now * 1.5m : l.Is(WEAK, request.Dealer) ? now * 0.75m : now
        );
        (decimal capped, int caps) = Walk(
            scaled,
            listeners,
            (l, now) => l.Is(INTANGIBLE, request.Target) ? Math.Min(now, 1m) : now
        );
        // ReSharper restore PossibleMultipleEnumeration
        return (Math.Max(0m, capped + patch), adders + scalers + caps);
    }

    private static (decimal Result, int Count) HpLost(
        CreatureId receiver,
        decimal amount,
        HpLossPhase phase,
        IEnumerable<Listener> listeners
    )
    {
        return phase == HpLossPhase.AfterUnblockedRedirect
            ? Walk(amount, listeners, (l, now) => l.Is(BUFFER, receiver) ? 0m : now)
            : (amount, 0);
    }

    private static (decimal Result, int Count) Walk(
        decimal amount,
        IEnumerable<Listener> listeners,
        Func<Listener, decimal, decimal> change
    )
    {
        int count = 0;

        foreach (Listener listener in listeners)
        {
            decimal before = amount;
            amount = change(listener, amount);
            if (amount != before)
                count++;
        }

        return (amount, count);
    }

    private static IReadOnlyList<Modifier> Trace(
        decimal amount,
        Ledger ledger,
        Func<IEnumerable<Listener>, (decimal Result, int Count)> calculate
    )
    {
        ModifierTrace<Listener> trace = new();
        IEnumerable<Listener> cut = trace.Cut(Listeners(ledger));
        return trace.Read(amount, () => calculate(cut), l => (l.Power, l.Owner));
    }

    private static List<Listener> Listeners(Ledger ledger)
    {
        return ledger.Creatures.SelectMany(c => c.Powers.Select(p => new Listener(p.Key, c.Id, p.Value))).ToList();
    }

    private sealed record Listener(string Power, CreatureId Owner, int Amount)
    {
        public bool Is(string power, CreatureId? owner)
        {
            return Power == power && Owner == owner;
        }
    }
}
