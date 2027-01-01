using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Forecasts each monster's move: its attack intents, as the game shows them, and the block, HP,
///     and powers that the move's own code gives, which no intent puts a number to. A monster attack
///     hits every living player, never a summon, once per repeat. A player who dies in the forecast
///     still takes the attacks that follow, so their overkill counts every attack they had to survive.
///     A monster that died earlier in the round takes no move, and one that dies partway through its
///     attack lands no further hits. The minions of a leader that died earlier take none either,
///     because the fight ends with it.
/// </summary>
internal sealed class IntentReader : IEffectReader
{
    private static readonly AccessTools.FieldRef<NIntent, AbstractIntent?> intentRef
        = AccessTools.FieldRefAccess<NIntent, AbstractIntent?>("_intent");

    private readonly FightCode code;
    private readonly CreatureMap map;
    private readonly ITurnStages stages;

    /// <summary>Creates a reader for one forecast.</summary>
    public IntentReader(CreatureMap map, ITurnStages stages, FightCode code)
    {
        this.code = code;
        this.map = map;
        this.stages = stages;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
    {
        if (step != RoundStep.EnemyActions || ledger[actor].Side != Side.Enemy || !stages.FightContinues(ledger))
            return [];

        Creature monster = map[actor];

        if (ledger[actor].NewMove is Lambda replaced)
            return Patched(monster, replaced, Replaced(monster, replaced, actor, ledger), ledger);

        // One that was dead before the round is waiting to come back.
        if (!ledger[actor].IsAlive && !monster.IsDead)
            return [];

        IEnumerable<ForecastEffect> planned = InPlan(monster, actor, ledger);
        return monster.Monster?.NextMove is
            { } next
            ? Patched(monster, FightCode.Of(next), planned, ledger)
            : planned;
    }

    /// <summary>
    ///     Returns <paramref name="effects"/>, which <paramref name="move"/> has, with everyone in doubt when
    ///     another mod has a patch on the move. The patch can do anything, and no intent says so. The move
    ///     itself is still the likeliest guess.
    /// </summary>
    private static IEnumerable<ForecastEffect> Patched(
        Creature monster,
        Lambda move,
        IEnumerable<ForecastEffect> effects,
        Ledger ledger
    )
    {
        return PatchReader.ChangesMove(monster, move)
            ? [.. effects, .. ledger.Creatures.Select(c => new LeaveOut(c.Id, SourceOf(monster)))]
            : effects;
    }

    /// <summary>
    ///     Returns what <paramref name="monster"/> does in <paramref name="move"/>, which took the place
    ///     of the one it planned.
    /// </summary>
    private IEnumerable<ForecastEffect> Replaced(Creature monster, Lambda move, CreatureId actor, Ledger ledger)
    {
        return code.Perform(
                monster,
                move,
                a => a is
                {
                    Damage:
                    { } damage,
                    Hits:
                    { } hits,
                }
                    ? MonsterAttack.Hits(actor, [new MonsterAttack(damage, hits)], [], CanBeHit)
                    : ledger.Alive(Side.Player).Select(p => new LeaveOut(p.Id, SourceOf(monster))),
                ledger
            )
            ?? (IEnumerable<ForecastEffect>)ledger.Creatures.Select(c => new LeaveOut(c.Id, SourceOf(monster)));
    }

    /// <summary>
    ///     Returns what <paramref name="monster"/> does in the move it plans, as the game has it.
    /// </summary>
    private IEnumerable<ForecastEffect> InPlan(Creature monster, CreatureId actor, Ledger ledger)
    {
        List<ForecastEffect> hits = MonsterAttack
            .Hits(actor, Attacks(Shown(monster)), Attacks(Planned(monster)), CanBeHit)
            .ToList();

        Lambda? next = monster.Monster?.NextMove is
            { } planned
            ? FightCode.Of(planned)
            : null;
        if (hits.Count > 0 && PatchReader.ChangesAttack(monster))
        {
            hits.AddRange(
                ledger
                    .Creatures.Where(c => c.Side == Side.Player || c.Id == actor)
                    .Select(c => new LeaveOut(c.Id, SourceOf(monster)))
            );
        }

        // A move that does more than attack shows an intent for that too, so its code has nothing to add.
        if (Planned(monster).All(i => i is AttackIntent and not DeathBlowIntent))
            return hits;

        bool attacked = false;
        IReadOnlyList<ForecastEffect>? move = next is null ? null : code.Perform(monster, next, _ => Attack(), ledger);

        return move is null ? [.. hits, .. Unread(monster, actor)] : attacked ? move : [.. hits, .. move];

        // The intents hold every hit of the move, which all land where its code attacks first.
        IEnumerable<ForecastEffect> Attack()
        {
            if (attacked)
                return [];

            attacked = true;
            return hits;
        }
    }

    /// <summary>
    ///     Returns what the intents of <paramref name="monster"/> still say when the code of its move
    ///     can't be read.
    /// </summary>
    private static IEnumerable<ForecastEffect> Unread(Creature monster, CreatureId actor)
    {
        // What these do to the monster itself, only the code says.
        if (Shown(monster)
            .Concat(Planned(monster))
            .Any(i => i is HealIntent or BuffIntent or SummonIntent or HiddenIntent or UnknownIntent))
            yield return new LeaveOut(actor, SourceOf(monster));

        if (Has<DefendIntent>(monster))
            yield return new ChangePower(actor, FightVocabulary.UNKNOWN_BLOCK, 1);

        if (Has<SummonIntent>(monster))
            yield return new Join(SourceOf(monster));

        if (Has<DeathBlowIntent>(monster))
            yield return new Kill(actor);
    }

    private static string SourceOf(Creature monster)
    {
        return monster.Monster!.Id.ToString();
    }

    /// <summary>
    ///     Whether <paramref name="monster"/> shows or plans an intent of the kind
    ///     <typeparamref name="T"/> names. Another mod can show one kind of attack as another while the
    ///     planned move still runs, or show a second move beside it.
    /// </summary>
    private static bool Has<T>(Creature monster) where T : AbstractIntent
    {
        return Shown(monster).Concat(Planned(monster)).OfType<T>().Any();
    }

    /// <summary>
    ///     Returns the intents that the game has on the screen for <paramref name="monster"/>.
    /// </summary>
    public static IEnumerable<AbstractIntent?> Shown(Creature monster)
    {
        // A creature has a node before that node is ready while its room loads.
        return NCombatRoom.Instance?.GetCreatureNode(monster) is
                { } node
            && node.IsNodeReady()
                ? node.IntentContainer.GetChildren().OfType<NIntent>().Select(intent => intentRef(intent))
                : [];
    }

    /// <summary>
    ///     Returns the intents of the move that <paramref name="monster"/> plans.
    /// </summary>
    public static IEnumerable<AbstractIntent?> Planned(Creature monster)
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
