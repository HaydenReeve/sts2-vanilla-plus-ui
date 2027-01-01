using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Powers;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Turns;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     How everyone in a fight is where the forecast ends. That is before anything of the players'
///     next turn has run, apart from the HP that <see cref="PlayerTurns.Costs"/> take in it.
/// </summary>
internal sealed class ForecastEnd
{
    /// <summary>
    ///     How many hits each player takes from <see cref="PlayerTurns.Costs"/>, if any.
    /// </summary>
    private readonly Dictionary<Creature, int> hits = [];

    private readonly int noted = CombatManager.Instance.History.Entries.Count();
    private readonly Dictionary<Creature, CreatureState> states;

    /// <summary>Everyone who is still to be hit.</summary>
    private readonly HashSet<Creature> waiting;

    /// <summary>Whether no hit is still to come.</summary>
    public bool IsWhole => waiting.Count == 0;

    /// <summary>
    ///     Everyone in the fight as the forecast ends.
    /// </summary>
    public IReadOnlyCollection<Creature> Creatures => states.Keys;

    /// <summary>
    ///     How <paramref name="creature"/> is at the end. The dead have left the fight by then, and no
    ///     longer change. Osty dies with its player.
    /// </summary>
    public CreatureState this[Creature creature]
    {
        get
        {
            CreatureState state = states.GetValueOrDefault(creature) ?? LedgerReader.StateOf(creature);
            bool diesWithPlayer = creature.Monster is Osty && !this[creature.PetOwner!.Creature].IsAlive;
            return diesWithPlayer ? state with { Hp = 0 } : state;
        }
    }

    /// <summary>
    ///     Reads <paramref name="combat"/> as it is now. When <paramref name="isNextTurn"/> is set, the
    ///     players' next turn is up, and this follows the HP of everyone who takes it.
    /// </summary>
    public ForecastEnd(ICombatState combat, bool isNextTurn)
    {
        states = combat.Creatures.ToDictionary(c => c, LedgerReader.StateOf);
        Ledger now = new(states.Values);

        foreach (PowerModel power in isNextTurn ? NextCosts(combat) : [])
        {
            hits[power.Owner] = hits.GetValueOrDefault(power.Owner) + HitsOf(power, now);
            power.ExecutionFinished += AfterHook;
        }

        waiting = [.. hits.Keys];
    }

    /// <summary>
    ///     Whether the end of <paramref name="creature"/> is known. It isn't when the fight ended before
    ///     its last hit, or when something that the forecast leaves out hit it first.
    /// </summary>
    public bool Knows(Creature creature)
    {
        return !waiting.Contains(creature);
    }

    private static IEnumerable<PowerModel> NextCosts(ICombatState combat)
    {
        IReadOnlyList<Player> again = CombatManager.Instance.PlayersTakingExtraTurn;
        return (again.Count > 0 ? again : combat.Players)
            .Where(p => p.Creature.IsAlive)
            .SelectMany(p => p.Creature.Powers)
            .Where(p => PlayerTurns.Costs.Contains(PowerKeys.Of(p)));
    }

    private int HitsOf(PowerModel power, Ledger now)
    {
        return power is PoisonPower
            ? PowerRules.PoisonHits(states[power.Owner], now, PowerKeys.Of(power), PowerKeys.Of<AccelerantPower>())
            : 1;
    }

    /// <summary>
    ///     Receives a power after each hook that the game runs for it. The game raises this in the middle
    ///     of its turn, so nothing may escape it. It stops once the turn's start is over.
    /// </summary>
    private void AfterHook(AbstractModel power)
    {
        ModEntry.Failsafe.Attempt(
            () =>
            {
                Creature owner = ((PowerModel)power).Owner;
                if (owner.Player!.PlayerCombatState!.Phase is PlayerTurnPhase.AutoPrePlay or PlayerTurnPhase.Play)
                    power.ExecutionFinished -= AfterHook;
                else
                    Follow(owner);
            },
            null
        );
    }

    /// <summary>
    ///     Takes the HP of <paramref name="owner"/> once every hit has landed, or while they are dead.
    ///     What saves a player from death acts after the hit, so a death isn't the last word. Poison has
    ///     no dealer, and a player deals the other hits to themselves.
    /// </summary>
    private void Follow(Creature owner)
    {
        List<DamageReceivedEntry> taken = CombatManager
            .Instance.History.Entries.Skip(noted)
            .OfType<DamageReceivedEntry>()
            .Where(e => e.Receiver == owner)
            .ToList();

        if (taken.Exists(e => e.CardSource is not null || (e.Dealer is not null && e.Dealer != owner)))
            return;

        states[owner] = states[owner] with { Hp = owner.CurrentHp };
        if (taken.Count == hits[owner] || owner.IsDead)
            _ = waiting.Remove(owner);
        else
            _ = waiting.Add(owner);
    }
}
