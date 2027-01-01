using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Follows the code of a mod that takes over a hit and deals it in parts, such as one that passes
///     what is left of it from a pet to the next. Each part lands, and everything answers it, before the
///     code goes on with what came of it.
/// </summary>
internal sealed class RelayReader(
    ICombatState combat,
    CreatureMap map,
    LedgerListeners listeners,
    PlayerTurns turns
)
{
    internal static object? LastStop;
    internal static bool Off;
    internal static int Traces;
    internal static long Ticks;
    internal static readonly List<string> Said = [];
    private ICombatState Combat => combat;
    private CreatureMap Map => map;
    private LedgerListeners Listeners => listeners;
    private PlayerTurns Turns => turns;

    private AbstractModel ModelOf(Relay relay)
    {
        return relay.Hit.Requests[0].Dealer is
            { } id && map[id].Monster is { } monster
            ? monster
            : map[relay.Hit.Requests[0].Target].Player!.Character;
    }

    private static readonly MethodInfo damage = AccessTools.FirstMethod(
        typeof(CreatureCmd),
        m => m.Name == nameof(CreatureCmd.Damage) && m.GetParameters().Any(p => p.Name == "targetData")
    );

    private static readonly MethodInfo loseHp = AccessTools.Method(typeof(Creature), nameof(Creature.LoseHpInternal));

    private static readonly IReadOnlyList<ForecastEffect> passes = new ForecastEffect[0];

    /// <summary>
    ///     Returns what becomes of <paramref name="hit"/>, or <see langword="null"/> when no mod takes it
    ///     over, or nobody can say for certain what it does with it.
    /// </summary>
    public IReadOnlyList<ForecastEffect>? Take(Hit hit, RoundStep step, bool isAnswer, Ledger ledger)
    {
        if (Off || step == RoundStep.CardPlay || !GameplayMods.Any || hit.Requests.All(r => map[r.Target].IsEnemy))
            return null;

        List<IReadOnlyList<ForecastEffect>?> taken = OtherMods
            .PatchesOn(damage)
            .Where(p => p.ReturnType == typeof(bool))
            .Select(p => GoOn(new Relay(p, hit, step, isAnswer), [(ledger, [])]))
            .Where(t => t != passes)
            .ToList();
        return taken is [var only] ? only : null;
    }

    private IReadOnlyList<ForecastEffect>? GoOn(Relay relay, ImmutableList<(Ledger After, object?[] Results)> played)
    {
        DamageRequest first = relay.Hit.Requests[0];
        Creature? dealer = first.Dealer is
            { } id
            ? map[id]
            : null;
        Dictionary<string, object?> given = new()
        {
            ["targetData"] = relay.Hit.Requests.Select(r => (object?)new DamageTargetData(map[r.Target])).ToArray(),
            ["amount"] = first.Amount,
            ["props"] = (int)GameDamageStages.Props(first.Flags),
            ["dealer"] = dealer,
            ["cardSource"] = null,
            ["cardPlay"] = null,
            ["modifyDamageHookType"] = (int)ModifyDamageHookType.All,
        };
        Parts parts = new(this, relay, played);
        CodeTracer tracer = new(parts);
        LastStop = null;
        Said.Add($"--- {relay.Patch.Name} isAnswer {relay.IsAnswer} part {played.Count}");
        Traces++;
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        Trace? end = tracer.Trace(
            relay.Patch,
            relay
                .Patch.GetParameters()
                .Select(p => p.ParameterType.IsByRef ? new Variable(null) : given.GetValueOrDefault(p.Name!, CodeTracer.Unknown))
                .ToArray()
        );

        LastStop = (tracer.Stopped, end, parts.Next.Count);
        Ticks += System.Diagnostics.Stopwatch.GetTimestamp() - began;
        if (tracer.Stopped is not null)
            return null;

        if (end is not null)
            return parts.Next.Count > 0 ? null : end.Result is 1 ? passes : end.Result is 0 ? [] : null;

        return parts.Next.Distinct().ToList() is [var next]
            ?
            [
                new Hit(next)
                {
                    Then = (events, now) => GoOn(relay, played.Add((now, ResultsOf(next, events))))
                        ?? now.Alive(Side.Player).Select(c => new LeaveOut(c.Id, damage.Name)).ToList(),
                },
            ]
            : null;
    }

    private object?[] ResultsOf(DamageRequest part, IReadOnlyList<LedgerEvent> events)
    {
        ValueProp props = GameDamageStages.Props(part.Flags);
        HitLanded? landed = events.OfType<HitLanded>().FirstOrDefault(h => h.Creature == part.Target);
        return events
            .OfType<HpLost>()
            .GroupBy(l => l.Creature)
            .Select(l => new DamageResult(map[l.Key], props)
                {
                    UnblockedDamage = l.Sum(h => h.Amount), OverkillDamage = l.Sum(h => h.Overkill),
                }
            )
            .Prepend(new DamageResult(map[part.Target], props) { BlockedDamage = landed?.Blocked ?? 0 })
            .GroupBy(r => r.Receiver)
            .Select(r => (object?)r.Last())
            .ToArray();
    }

    private sealed record Relay(MethodInfo Patch, Hit Hit, RoundStep Step, bool IsAnswer);

    private sealed record Landed : PlayedStep;

    /// <summary>
    ///     Knows the fight as it is after each part of the hit that has landed.
    /// </summary>
    private sealed class Parts(
        RelayReader owner,
        Relay relay,
        ImmutableList<(Ledger After, object?[] Results)> played
    ) : ICallReader
    {
        private readonly FightVocabulary[] known = played
            .Select(p => new FightVocabulary(
                    owner.Combat,
                    p.After,
                    owner.Listeners,
                    owner.Turns,
                    relay.Step,
                    owner.ModelOf(relay)
                )
            )
            .ToArray();

        public List<DamageRequest> Next { get; } = [];

        public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
        {
            Call? call = ReadCall(method, arguments, at);
            return call;
        }

        private Call? ReadCall(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
        {
            if (method.DeclaringType == typeof(CreatureCmd) && method.Name == nameof(CreatureCmd.Damage))
            {
                int part = at.Steps.Count;
                if (part < played.Count - 1)
                    return new Call(played[part + 1].Results, [new Landed()]);

                Command command = new(method, arguments, at);
                if (command.Targets is not [CardTarget.One target]
                    || command["amount"] is not decimal amount
                    || command.Flags is not
                        { } flags
                    || command["dealer"] is not (null or Creature))
                    return Call.Unreadable;

                DamageRequest first = relay.Hit.Requests[0];
                Next.Add(new DamageRequest(target.Id, amount, CreatureMap.TryIdOf(command["dealer"] as Creature), flags, first.Source)
                {
                    IsSpared = Spares(owner.Map[target.Id], at),
                });
                return Call.Ends;
            }

            if (method.Name == "GetCreature" && arguments is [ICombatState fight, uint number])
                return new Call(fight.Creatures.FirstOrDefault(c => c.CombatId == number));

            return known[at.Steps.Count].Read(method, arguments, new Quiet(at));
        }

        private static bool Spares(Creature target, ITracePoint at)
        {
            return OtherMods
                .PatchesOn(loseHp)
                .Any(p => at.Follow(
                        p,
                        p.GetParameters()
                            .Select(q => q.Name switch
                                {
                                    "__instance" => target,
                                    "amount" => 1m,
                                    _ when q.ParameterType.IsByRef => new Variable(null),
                                    _ => CodeTracer.Unknown,
                                }
                            )
                            .ToArray()
                    )
                    is { Result: 0 }
                );
        }

        public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
        {
            return method.DeclaringType != typeof(CreatureCmd) && known[0].IsChanged(method, arguments, new Quiet(at));
        }

        public bool IsCurrent(FieldInfo field, object? holder, ITracePoint at)
        {
            return known[0].IsCurrent(field, holder, at);
        }

        public bool CanWrite(FieldInfo field)
        {
            return known[0].CanWrite(field);
        }

        public IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method)
        {
            return null;
        }

        public bool IsUnset(FieldInfo scope, ITracePoint at)
        {
            bool unset = OtherMods.IsUnset(scope, owner.Combat, relay.IsAnswer, at);
            return unset;
        }
    }

    /// <summary>
    ///     A place in the code from where the parts that have landed are no longer to come.
    /// </summary>
    private sealed class Quiet(ITracePoint at) : ITracePoint
    {
        public ImmutableDictionary<(object Holder, object Name), object?> Memory => at.Memory;
        public ImmutableList<object> Steps => [];

        public object? Look(object holder, object name, Func<object?> read)
        {
            return at.Look(holder, name, read);
        }

        public object?[] LookAll(Func<IEnumerable<object?>> read)
        {
            return at.LookAll(read);
        }

        public Trace? Follow(MethodBase method, IReadOnlyList<object?> values, Trace? after = null)
        {
            return at.Follow(method, values, after);
        }

        public IReadOnlyList<Trace>? FollowEach(MethodBase method, IReadOnlyList<object?> values, Trace? after = null)
        {
            return at.FollowEach(method, values, after);
        }
    }
}
