using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     The model of an orb in a test, which says how many times its passive triggers at once.
/// </summary>
internal sealed record FakeOrb(int Triggers = 1);

/// <summary>
///     Nothing changes the value of an orb, and a kind to channel is the orb itself. Anything that
///     answers an orb adds one to a power of its owner, for each orb channelled and each target of an
///     evoke.
/// </summary>
internal sealed class FakeOrbStages : IOrbStages
{
    public const string CHANNELLED = "Channelled";
    public const string EVOKED = "Evoked";

    /// <summary>
    ///     Stands for a kind of orb that nobody can read.
    /// </summary>
    public const string STRANGE = "Strange";

    public decimal ModifyValue(Orb orb, decimal amount, Ledger ledger)
    {
        return amount;
    }

    public int? TriggersOf(Orb orb, RoundStep step, Ledger ledger)
    {
        return ((FakeOrb)orb.Model).Triggers;
    }

    public Orb? Make(CreatureId owner, object kind, OrbRow row)
    {
        return kind as Orb;
    }

    public IEnumerable<ForecastEffect> AfterChannelled(CreatureId owner, Orb orb, RoundStep step, Ledger ledger)
    {
        return [new ChangePower(owner, CHANNELLED, 1)];
    }

    public IEnumerable<ForecastEffect> AfterEvoked(
        Orb orb,
        IReadOnlyList<CreatureId> targets,
        RoundStep step,
        Ledger ledger
    )
    {
        return targets.Select(t => new ChangePower(t, EVOKED, 1));
    }

    public IReadOnlyList<ForecastEffect> Unread(object cause, RoundStep step, Ledger ledger)
    {
        return ledger.Creatures.Select(c => new LeaveOut(c.Id, $"{(cause as Orb)?.Source ?? cause}")).ToList();
    }
}
