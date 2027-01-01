using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Cards;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Knows of the fight only what holds until the round is over, to find out whether another mod's
///     code would do anything to <paramref name="about"/> at any moment of it, or while
///     <paramref name="card"/> is played. <paramref name="lives"/> says whether the creature is alive
///     then, if that is sure.
/// </summary>
internal sealed class AnyMoment(Creature about, CardModel? card, bool? lives) : ICallReader
{
    /// <summary>
    ///     The commands that can't kill the creature they name, and the game's own code behind them. Most
    ///     keep it alive for longer.
    /// </summary>
    private static readonly HashSet<string> helping =
    [
        nameof(CreatureCmd.GainBlock), nameof(CreatureCmd.Heal), nameof(CreatureCmd.GainMaxHp),
        nameof(CreatureCmd.SetMaxHp), nameof(Creature.SetMaxHpInternal),
    ];

    /// <summary>
    ///     What the game tells everyone when a creature gains HP, block, or a power.
    /// </summary>
    private static readonly string[] gains =
    [
        nameof(AbstractModel.AfterCurrentHpChanged), nameof(AbstractModel.BeforeBlockGained),
        nameof(AbstractModel.AfterModifyingBlockAmount), nameof(AbstractModel.AfterBlockGained),
        nameof(AbstractModel.BeforePowerAmountChanged), nameof(AbstractModel.AfterPowerAmountChanged),
    ];

    /// <summary>
    ///     What the game tells each model that has changed how much of a power a creature gains. Many only
    ///     flash there.
    /// </summary>
    private static readonly string[] changes =
    [
        nameof(AbstractModel.AfterModifyingPowerAmountGiven), nameof(AbstractModel.AfterModifyingPowerAmountReceived),
    ];

    /// <summary>
    ///     What the game asks each model to find out whether it changes how much of a power a creature
    ///     gains.
    /// </summary>
    private static readonly string[] amounts =
    [
        nameof(AbstractModel.ModifyPowerAmountGivenAdditive), nameof(AbstractModel.ModifyPowerAmountGivenMultiplicative),
        nameof(AbstractModel.TryModifyPowerAmountReceived),
    ];

    /// <summary>
    ///     The names of what the code has asked creatures for.
    /// </summary>
    public HashSet<object> Asked { get; } = [];

    /// <summary>
    ///     Whether the code may run inside one of the game's commands, to answer it.
    /// </summary>
    public bool IsAnswer { get; init; } = true;

    /// <summary>
    ///     Whose turn the code runs in, and whether the round has moved on by then, or
    ///     <see langword="null"/> when that isn't sure.
    /// </summary>
    public (CombatSide Side, bool IsNext)? Turn { get; init; }

    /// <summary>
    ///     Whether to pass by what the code does to an enemy, as long as it leaves the players' side as it
    ///     would have been.
    /// </summary>
    public bool PassesEnemies { get; init; }

    /// <summary>
    ///     Whether both sides have made their last attack of the round by the time the code runs.
    /// </summary>
    public bool IsAfterAttacks { get; init; }

    /// <summary>
    ///     Whether the code has given a power that only changes attacks, after the last attack of the
    ///     round.
    /// </summary>
    public bool HasGivenLate { get; private set; }

    public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        if (method.DeclaringType == typeof(Creature))
            Asked.Add(method.Name);

        if ((PassesEnemies || IsAfterAttacks)
            && ReadSide(method, arguments, at) is
                { } side)
            return side;

        // The dead leave the combat, but a player who dies stays.
        if (method.Name == "get_Players" && arguments is [ICombatState combat])
            return new Call(PlayersOf(combat, at));

        // While a card is played, these are all as they are now.
        if ((card is null ? ReadTurn(method, arguments, at) : CardVocabulary.ReadKeywords(method, arguments, at)) is
            { } now)
            return now;

        if (lives is not null
            && method.Name is "get_IsAlive" or "get_IsDead"
            && arguments is [Creature asked]
            && asked == about)
            return new Call(method.Name == "get_IsAlive" == lives ? 1 : 0);

        return CardVocabulary.ReadAnywhere(method, arguments, at)
            ?? (method.DeclaringType!.Namespace == typeof(CreatureCmd).Namespace ? Call.Unreadable : null);
    }

    public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return PassesEnemies && Spares(method, arguments, at)
            ? OtherMods.Act(method, arguments, at)
            : CardVocabulary.IsChanged(method, arguments, card, at, about);
    }

    public bool IsCurrent(FieldInfo field, object? holder, ITracePoint at)
    {
        return card is null ? IsLasting(field, holder) : IsFixed(field, holder);
    }

    public bool CanWrite(FieldInfo field)
    {
        return CardVocabulary.CanKeep(field);
    }

    public IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method)
    {
        return OtherMods.NotesOf(method);
    }

    public bool IsUnset(FieldInfo scope, ITracePoint at)
    {
        return OtherMods.IsUnset(scope, about.CombatState, IsAnswer, at);
    }

    /// <summary>
    ///     Reads a call that goes by the side a creature is on, or that <see cref="Spares"/> or
    ///     <see cref="GivesLate"/> allows.
    /// </summary>
    private Call? ReadSide(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return (method.Name, arguments) switch
        {
            ("get_Enemies" or "get_HittableEnemies", [ICombatState]) => Every(CombatSide.Enemy),
            ("get_Allies" or "get_PlayerCreatures", [ICombatState]) => Every(CombatSide.Player),
            ("GetTeammatesOf", [ICombatState, AnyCreature creature]) => Every(creature.Side),
            ("GetOpponentsOf", [ICombatState, AnyCreature creature]) => Every(
                creature.Side == CombatSide.Enemy ? CombatSide.Player : CombatSide.Enemy
            ),
            ("get_Side", [AnyCreature creature]) => new Call((int)creature.Side),
            ("get_CombatState", [AnyCreature]) => new Call(about.CombatState),
            ("get_CombatState", [AnyModel]) => new Call(about.CombatState),
            ("get_RunState", [AnyPlayer]) => new Call(about.CombatState!.RunState),
            ("get_Player", [AnyCreature
            {
                Side: CombatSide.Enemy,
            }]) => new Call(null),
            ("get_Creature", [AnyPlayer]) => new Call(new AnyCreature(CombatSide.Player)),
            ("get_Owner", [AnyModel owned]) => new Call(
                owned.Kind == typeof(CardModel) ? new AnyPlayer() : new AnyCreature(owned.Side)
            ),
            _ => (PassesEnemies && Spares(method, arguments, at)) || GivesLate(method, arguments, at)
                ? new Call(CodeTracer.Unknown)
                : null,
        };

        static Call Every(CombatSide side)
        {
            return new Call(new Crowd(new AnyCreature(side), typeof(IReadOnlyList<Creature>)));
        }
    }

    /// <summary>
    ///     Whether a call is a command that only changes enemies, in a way that doesn't matter to
    ///     anyone else while they all live. <see cref="ReactionReader"/> looks out for the deaths.
    /// </summary>
    private bool Spares(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        Type type = method.DeclaringType!;
        if ((type != typeof(CreatureCmd) && type != typeof(PowerCmd) && type != typeof(Creature))
            || SideChanged(method, arguments) != CombatSide.Enemy)
            return false;

        return (type == typeof(PowerCmd)
                ? GiftOf(method, arguments) is
                    { } kind
                && EnemyPowers.KeepToTheirOwner(kind)
                && (IsAfterAttacks || Turn?.IsNext == true || !EnemyPowers.MayStopTheMove(kind, Turn?.Side == CombatSide.Enemy))
                : helping.Contains(method.Name))
            && !IsAnswered(at);
    }

    /// <summary>
    ///     Whether a call gives a power that only changes attacks, after the last attack of the round.
    ///     <see cref="ModelCode"/> looks out for what may use it before the forecast ends.
    /// </summary>
    private bool GivesLate(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        bool gives = IsAfterAttacks
            && method.DeclaringType == typeof(PowerCmd)
            && GiftOf(method, arguments) is
                { } kind
            && ModelCode.OnlyChangesAttacks(kind, at);
        HasGivenLate |= gives;
        return gives;
    }

    /// <summary>
    ///     Returns the side of the creatures that a call changes, if it is sure.
    /// </summary>
    private static CombatSide? SideChanged(MethodBase method, IReadOnlyList<object?> arguments)
    {
        ParameterInfo? target = Array.Find(
            method.GetParameters(),
            p => p.Name is "target" or "targets" or "creature" or "creatures"
        );
        return AnyCreature.SideOf(!method.IsStatic ? arguments[0] : target is null ? null : arguments[target.Position]);
    }

    /// <summary>
    ///     Returns the type of the power that a call to <see cref="PowerCmd"/> gives, if it is sure and
    ///     nobody on the other side gives it. Some powers of the players answer one that they give.
    /// </summary>
    private static Type? GiftOf(MethodBase method, IReadOnlyList<object?> arguments)
    {
        ParameterInfo? applier = Array.Find(method.GetParameters(), p => p.Name == "applier");
        return method.Name == nameof(PowerCmd.Apply)
            && applier is not null
            && (arguments[applier.Position] is null
                || (SideChanged(method, arguments) is
                        { } side
                    && AnyCreature.SideOf(arguments[applier.Position]) == side))
                ? KindOf(method, arguments)
                : null;
    }

    /// <summary>
    ///     Whether another mod has a relic or a power in the fight that hears of what a creature gains. None
    ///     of the game's own does anything for an enemy that helps itself.
    /// </summary>
    private bool IsAnswered(ITracePoint at)
    {
        return at.Look(
            about.CombatState!,
            nameof(IsAnswered),
            () => about
                .CombatState!.IterateHookListeners()
                .Any(l => !LedgerListeners.IsFromGame(l)
                    && FightCode.HolderOf(l) is not null
                    && (gains.Any(h => ModelCode.Answers(l.GetType(), h))
                        || (changes.Any(ModelCode.AnswersOf(l.GetType()).ContainsKey) && ChangesGifts(l)))
                )
        ) is not false;
    }

    /// <summary>
    ///     Whether <paramref name="listener"/> may change how much of a power an enemy gains from its own
    ///     side. The game tells it of the change only then.
    /// </summary>
    private bool ChangesGifts(AbstractModel listener)
    {
        CodeTracer tracer = new(new AnyMoment(about, null, null) { PassesEnemies = true });
        return ModelCode
            .HooksOf(listener.GetType())
            .Where(h => amounts.Contains(h.Name))
            .Any(h => ResultOf(h) is not
                    { } result
                || !result.Equals(ResultOf(h.GetBaseDefinition()))
            );

        object? ResultOf(MethodInfo method)
        {
            IEnumerable<object?> given = method
                .GetParameters()
                .Select(p => p.ParameterType == typeof(Creature) ? new AnyCreature(CombatSide.Enemy) :
                    p.ParameterType.IsByRef ? new Variable(CodeTracer.Unknown) : CodeTracer.Unknown
                );
            return ModelCode.Follow(tracer, method, [listener, .. given])?.Result;
        }
    }

    /// <summary>
    ///     Returns the type of the power that a call to <see cref="PowerCmd"/> gives, if it is sure.
    /// </summary>
    private static Type? KindOf(MethodBase method, IReadOnlyList<object?> arguments)
    {
        return method.IsGenericMethod
            ? method.GetGenericArguments()[0]
            : arguments.OfType<Stub>().Select(s => s.Type).FirstOrDefault(t => t?.IsAssignableTo(typeof(PowerModel)) == true);
    }

    // Apart from Read, where the lambda's captures would be made for every call.
    private static object?[] PlayersOf(ICombatState combat, ITracePoint at)
    {
        return at.LookAll(() => combat.Players);
    }

    /// <summary>
    ///     Reads a call that asks how far the fight has come.
    /// </summary>
    private Call? ReadTurn(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return (method.Name, arguments) switch
        {
            ("get_CurrentSide", [ICombatState]) => new Call(Turn is null ? CodeTracer.Unknown : (int)Turn.Value.Side),
            ("get_RoundNumber", [ICombatState fight]) => new Call(NumberOf(fight, () => fight.RoundNumber)),
            ("get_TurnNumber", [PlayerCombatState state]) => new Call(NumberOf(state, () => state.TurnNumber)),
            _ => null,
        };

        object? NumberOf(object counter, Func<int> now)
        {
            return Turn is
                { } turn
                ? at.Look(counter, (method, turn), () => now() + (turn.IsNext ? 1 : 0))
                : CodeTracer.Unknown;
        }
    }

    /// <summary>
    ///     Whether <paramref name="field"/> of <paramref name="holder"/> is <see cref="IsFixed"/>, and the
    ///     end of the turn leaves it alone as well.
    /// </summary>
    public static bool IsLasting(FieldInfo field, object? holder)
    {
        return IsFixed(field, holder)
            && holder switch
            {
                CardPile => field.Name != "_cards",
                CombatHistory => false,
                PlayerCombatState => field.Name is not ("_energy" or "_stars" or "_phase"),
                _ => true,
            };
    }

    /// <summary>
    ///     Whether nothing in a round changes <paramref name="field"/> of <paramref name="holder"/> but a
    ///     model that keeps notes there. A creature in a model's static field is a note of who did something
    ///     last, which the next one to do it changes.
    /// </summary>
    public static bool IsFixed(FieldInfo field, object? holder)
    {
        return holder switch
        {
            null => !(field.FieldType == typeof(Creature) && ModelCode.ModelOf(field) is not null),
            Creature => field.Name is not ("_currentHp" or "_maxHp" or "_block" or "_powers"),
            PowerModel => field.Name != "_amount",
            CombatState => field.Name is not ("_enemies" or "_allies"),
            _ => true,
        };
    }
}
