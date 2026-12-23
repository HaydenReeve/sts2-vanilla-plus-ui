using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts each monster's attack intents, as the game shows them. A monster attack hits every
///     living player, never a summon, once per repeat. A player who dies in the forecast still takes
///     the attacks that follow, so their overkill counts every attack they had to survive. A monster
///     that died earlier in the round takes no move, and one that dies partway through its attack
///     lands no further hits. The minions of a leader that died earlier take none either, because the
///     fight ends with it.
/// </summary>
internal sealed class IntentReader : IEffectReader
{
    private static readonly AccessTools.FieldRef<NIntent, AbstractIntent?> intentRef
        = AccessTools.FieldRefAccess<NIntent, AbstractIntent?>("_intent");

    private readonly CreatureMap map;
    private readonly ITurnStages stages;

    public IntentReader(CreatureMap map, ITurnStages stages)
    {
        this.map = map;
        this.stages = stages;
    }

    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        return step == RoundStep.EnemyActions
            && ledger[actor].Side == Side.Enemy
            && ledger[actor].IsAlive
            && stages.FightContinues(ledger)
                ? MonsterAttack.Hits(actor, Attacks(Shown(map[actor])), Attacks(Planned(map[actor])), CanBeHit)
                : [];
    }

    /// <summary>
    ///     Whether <paramref name="monster"/> shows or plans an intent of the kind
    ///     <typeparamref name="T"/> names. Another mod can show one kind of attack as another while the
    ///     planned move still runs, or show a second move beside it.
    /// </summary>
    public static bool Has<T>(Creature monster) where T : AbstractIntent
    {
        return Shown(monster).Concat(Planned(monster)).OfType<T>().Any();
    }

    private static IEnumerable<AbstractIntent?> Shown(Creature monster)
    {
        // A creature has a node before that node is ready while its room loads.
        return NCombatRoom.Instance?.GetCreatureNode(monster) is
                { } node
            && node.IsNodeReady()
                ? node.IntentContainer.GetChildren().OfType<NIntent>().Select(intent => intentRef(intent))
                : [];
    }

    private static IEnumerable<AbstractIntent?> Planned(Creature monster)
    {
        return monster.Monster?.NextMove?.Intents ?? [];
    }

    private static MonsterAttack?[] Attacks(IEnumerable<AbstractIntent?> intents)
    {
        return intents
            .Select(intent => intent is AttackIntent attack
                ? new MonsterAttack(attack.DamageCalc?.Invoke() ?? 0m, attack.Repeats)
                : null
            )
            .ToArray();
    }

    private bool CanBeHit(CreatureState creature)
    {
        return creature.Side == Side.Player && creature.OwnerId is null && map[creature.Id].IsAlive;
    }
}
