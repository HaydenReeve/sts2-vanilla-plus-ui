using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Counts the cards that the players may draw before the forecast ends, for an effect that waits for
///     a number of them. It counts too many rather than too few. What lowers a draw doesn't count,
///     and a player with a draw that can't be read counts as filling a hand.
/// </summary>
internal static class Draws
{
    /// <summary>
    ///     How many cards the game deals each player as a turn starts, before anything changes it.
    /// </summary>
    private const decimal HAND_DRAW = 5m;

    /// <summary>
    ///     How many methods of its own one hook of a model can lead to.
    /// </summary>
    private const int MAX_METHODS = 200;

    private const BindingFlags INSTANCE = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly string[] answering =
    [
        nameof(AbstractModel.AfterCardDrawnEarly), nameof(AbstractModel.AfterCardDrawn),
    ];

    private static readonly string[] sizing =
    [
        nameof(AbstractModel.ModifyHandDraw), nameof(AbstractModel.ModifyHandDrawLate),
    ];

    /// <summary>
    ///     What may draw cards between the end of the players' turn and the start of their next, beside
    ///     the hand that the game deals.
    /// </summary>
    private static readonly OverrideFinder drawing = new(
        typeof(AbstractModel).Assembly,
        [
            .. UnreadEffects.Acting, nameof(AbstractModel.AfterDamageReceived), nameof(AbstractModel.AfterDeath),
            nameof(AbstractModel.AfterHandEmptied),
        ],
        MayDraw
    );

    private static readonly OverrideFinder acting = new(
        typeof(AbstractModel).Assembly,
        answering,
        UnreadEffects.ChangesHpOrBlock
    );

    private static readonly OverrideFinder actingOtherwise = new(
        typeof(AbstractModel).Assembly,
        UnreadEffects.Acting.Except(answering),
        UnreadEffects.ChangesHpOrBlock
    );

    /// <summary>
    ///     The powers that raise their own amount as the round goes on.
    /// </summary>
    private static readonly OverrideFinder growing = new(
        typeof(AbstractModel).Assembly,
        UnreadEffects.Acting,
        m => m.DeclaringType == typeof(PowerCmd) && m.Name is nameof(PowerCmd.Apply) or nameof(PowerCmd.ModifyAmount)
    );

    /// <summary>
    ///     Stands for a drawn card that isn't the one that waits for it.
    /// </summary>
    private static readonly Stub otherCard = new(typeof(CardModel));

    private static readonly ConcurrentDictionary<Type, IReadOnlyList<MethodInfo>> sizers = new();
    private static readonly ConcurrentDictionary<Type, (IReadOnlySet<FieldInfo>? Fields, bool Vars)> written = new();

    /// <summary>
    ///     Reads everything here about <paramref name="type"/>, so that later calls find it.
    /// </summary>
    public static void ReadAhead(Type type)
    {
        WaitsForDraws(type);
        drawing.Matches(type);
        if (SizersOf(type).Count > 0)
        {
            growing.Matches(type);
            WrittenBy(type);
        }
    }

    /// <summary>
    ///     Whether the next hand can run out the draw pile of <paramref name="player"/>. A hand is
    ///     never large enough for a pile of ten cards.
    /// </summary>
    public static bool MayShuffle(Player player)
    {
        return PileType.Draw.GetPile(player).Cards.Count < CardPile.MaxCardsInHand;
    }

    /// <summary>
    ///     Whether the next hand can hold <paramref name="card"/>. What is in this one is discarded first.
    /// </summary>
    public static bool MayBeDrawn(CardModel card)
    {
        return card.Pile?.Type switch
        {
            PileType.Draw => true,
            PileType.Discard or PileType.Hand => MayShuffle(card.Owner),
            _ => false,
        };
    }

    /// <summary>
    ///     Whether a drawn card is all that makes a model of <paramref name="type"/> change HP or block.
    /// </summary>
    public static bool WaitsForDraws(Type type)
    {
        return acting.Matches(type) && !actingOtherwise.Matches(type);
    }

    /// <summary>
    ///     Whether the cards still to be drawn may make <paramref name="effect"/>, which
    ///     <paramref name="holder"/> has, act once <paramref name="played"/> has been.
    /// </summary>
    public static bool MaySetOff(AbstractModel effect, Creature holder, ICombatState combat, PlayedCard? played)
    {
        int draws = combat.Players.Where(p => p.Creature.IsAlive).Sum(p => Count(p, combat, played));
        // Which card comes next is hidden, and so is who draws it first.
        object? next = effect is CardModel card && !MayBeDrawn(card) ? otherCard : CodeTracer.Unknown;
        return KnownAnswers.Get(
            combat,
            (nameof(MaySetOff), effect, draws, next),
            true,
            reads => ActsWithin(effect, holder, next, draws, reads)
        );
    }

    /// <summary>
    ///     Follows what <paramref name="effect"/> does for one drawn card after another, each from what the
    ///     last one left, and returns whether it may do something within <paramref name="draws"/> of them.
    ///     Each of them is <paramref name="card"/>.
    /// </summary>
    private static bool ActsWithin(AbstractModel effect, Creature holder, object? card, int draws, Reads reads)
    {
        CodeTracer tracer = new(new AnyMoment(holder, null, null), reads);
        List<MethodInfo> hooks = answering.Select(h => OwnHook(effect.GetType(), h)).OfType<MethodInfo>().ToList();
        Trace left = Trace.Empty;

        for (int drawn = 0; drawn < draws; drawn++)
        {
            foreach (MethodInfo hook in hooks)
            {
                IEnumerable<object?> given = hook
                    .GetParameters()
                    .Select(p => p.ParameterType == typeof(CardModel) ? card : CodeTracer.Unknown);
                object?[] values = [effect, .. given];
                if (ModelCode.Follow(tracer, hook, values, left) is not
                        {
                            Steps.Count: 0,
                        } trace)
                    return true;

                left = trace;
            }
        }

        return false;
    }

    /// <summary>
    ///     Returns the most cards that <paramref name="player"/> may draw before the forecast ends, or a
    ///     full hand when one of the draws can't be read.
    /// </summary>
    private static int Count(Player player, ICombatState combat, PlayedCard? played)
    {
        IEnumerable<AbstractModel> held = [.. player.Creature.Powers, .. UnreadEffects.HeldBy(player)];
        bool isKnown = !held.Any(m => drawing.Matches(m.GetType()))
            && !RulesMayDraw(combat, played)
            // A card that makes someone draw now has no forecast while something waits for draws.
            && played?.Play.Steps?.OfType<CardPower>().Any(p => ChangesHandDraw(p, player)) != true;
        if (!isKnown)
            return CardPile.MaxCardsInHand;

        int hand = HandDraw(player, combat);
        return played is null && !MayAddCards(combat) ? Math.Min(hand, CardsOf(player)) : hand;
    }

    private static bool ChangesHandDraw(CardPower given, Player player)
    {
        return SizersOf(PowerKeys.ModelOf(given.PowerId).GetType()).Count > 0
            && (given.Target is not CardTarget.One one || one.Id == CreatureMap.IdOf(player.Creature));
    }

    /// <summary>
    ///     Whether a rule of the run may draw cards, or have a player draw more, once it has seen
    ///     <paramref name="played"/>.
    /// </summary>
    private static bool RulesMayDraw(ICombatState combat, PlayedCard? played)
    {
        return combat
            .IterateHookListeners()
            .Any(l => l is not BadgeModel
                && FightCode.HolderOf(l) is null
                && drawing.Matches(l.GetType())
                // Any turn will do, because this only asks for the most that they may draw.
                && ModelCode.Acts(l, combat, true, played)
            );
    }

    /// <summary>
    ///     Whether an enemy is about to put cards in a player's piles, which can hold too few for a hand.
    /// </summary>
    private static bool MayAddCards(ICombatState combat)
    {
        return combat.Enemies.Any(e => e.IsAlive
            && e.Monster?.NextMove.Intents.All(i => i is AttackIntent or BuffIntent or DefendIntent) != true
        );
    }

    /// <summary>
    ///     Returns how many cards <paramref name="player"/> has that the next hand can hold. The hand that
    ///     the turn leaves is discarded, and shuffled in when the draw pile runs out.
    /// </summary>
    private static int CardsOf(Player player)
    {
        PileType[] piles = [PileType.Hand, PileType.Draw, PileType.Discard];
        return piles.Sum(p => p.GetPile(player).Cards.Count);
    }

    /// <summary>
    ///     Returns the most cards that the game deals <paramref name="player"/> as their next turn starts,
    ///     which is a full hand when that can't be read.
    /// </summary>
    private static int HandDraw(Player player, ICombatState combat)
    {
        return KnownAnswers.Get(
            combat,
            (nameof(HandDraw), player),
            CardPile.MaxCardsInHand,
            reads => HandDraw(player, combat, reads)
        );
    }

    private static int HandDraw(Player player, ICombatState combat, Reads reads)
    {
        CodeTracer tracer = new(new NextTurn(player), reads);
        // A patch can have the game draw more, whatever the models say.
        MethodInfo size = ((Delegate)Hook.ModifyHandDraw).Method;
        MethodInfo draw = typeof(CardPileCmd)
            .GetMethods()
            .Single(m => m.Name == nameof(CardPileCmd.Draw) && m.GetParameters().Length == 4);
        if (tracer.IsChanged(size, [combat, player, HAND_DRAW, new Variable(null)], Trace.Empty)
            || tracer.IsChanged(draw, [CodeTracer.Unknown, HAND_DRAW, player, 1], Trace.Empty))
            return CardPile.MaxCardsInHand;

        object?[] listeners = reads.NoteAll(() =>
            combat
                .IterateHookListeners()
                .Where(l => SizersOf(l.GetType()).Count > 0 && !GameplayMods.IsCosmetic(l.GetType()))
        );
        decimal count = HAND_DRAW;

        foreach (string hook in sizing)
        {
            foreach (object listener in listeners.OfType<object>())
            {
                if (SizersOf(listener.GetType()).FirstOrDefault(h => h.Name == hook) is not
                    { } method)
                    continue;

                if (ModelCode.Follow(tracer, method, [listener, player, count]) is not
                        {
                            Steps.Count: 0, Result: decimal sized,
                        })
                    return CardPile.MaxCardsInHand;

                // What lowers the draw can be gone by then.
                count = Math.Max(count, sized);
            }
        }

        return (int)Math.Min(Math.Ceiling(count), CardPile.MaxCardsInHand);
    }

    /// <summary>
    ///     Whether a call to <paramref name="method"/> can draw cards: by itself, through a card that it
    ///     plays, or through a power that has a player draw more.
    /// </summary>
    private static bool MayDraw(MethodBase method)
    {
        Type? type = method.DeclaringType;
        return (type == typeof(CardPileCmd)
                && (method.Name.StartsWith(nameof(CardPileCmd.Draw), StringComparison.Ordinal)
                    || method.Name == nameof(CardPileCmd.AutoPlayFromDrawPile)))
            || (type == typeof(CardCmd) && method.Name is nameof(CardCmd.AutoPlay) or nameof(CardCmd.DiscardAndDraw))
            || (type == typeof(PowerCmd)
                && method.IsGenericMethod
                && method.GetGenericArguments().Any(p => SizersOf(p).Count > 0));
    }

    private static IReadOnlyList<MethodInfo> SizersOf(Type type)
    {
        return sizers.GetOrAdd(type, static t => sizing.Select(h => OwnHook(t, h)).OfType<MethodInfo>().ToList());
    }

    /// <summary>
    ///     Returns the <paramref name="hook"/> of <paramref name="type"/>, or <see langword="null"/> when
    ///     it has no code of its own there.
    /// </summary>
    private static MethodInfo? OwnHook(Type type, string hook)
    {
        return type.GetMethod(hook) is
            {
                DeclaringType: var declarer,
            } method
            && declarer != typeof(AbstractModel)
                ? method
                : null;
    }

    /// <summary>
    ///     Returns the fields that a model of <paramref name="type"/> writes to in the hooks of a round, or
    ///     <see langword="null"/> when it may write to any, and whether it changes its variables there.
    /// </summary>
    private static (IReadOnlySet<FieldInfo>? Fields, bool Vars) WrittenBy(Type type)
    {
        return written.GetOrAdd(
            type,
            static t =>
            {
                HashSet<FieldInfo> fields = [];
                bool vars = false;

                foreach (MethodInfo hook in UnreadEffects.Acting.Select(h => OwnHook(t, h)).OfType<MethodInfo>())
                {
                    // Nothing is a match, so it only finds one in code that it can't read.
                    if (CodeSearch.Reaches(
                            hook,
                            MAX_METHODS,
                            Note,
                            called => IsOwn(called, t) ? [VersionIn(t, called)] : []
                        ))
                        return (null, true);
                }

                return (fields, vars);

                bool Note(MethodBase method, IReadOnlyList<Instruction> code)
                {
                    fields.UnionWith(
                        code
                            .Where(i => i.Op.Name!.StartsWith("st", StringComparison.Ordinal))
                            .Select(i => i.Operand)
                            .OfType<FieldInfo>()
                    );
                    vars |= code.Any(i => i.Operand is MethodBase
                        {
                            Name: "set_BaseValue",
                        }
                    );
                    return false;
                }
            }
        );

        static bool IsOwn(MethodBase called, Type type)
        {
            return called.DeclaringType is
                { } declarer
                && declarer != typeof(AbstractModel)
                && declarer.IsAssignableFrom(type);
        }

        static MethodBase VersionIn(Type type, MethodBase called)
        {
            return called is MethodInfo
                {
                    IsVirtual: true,
                } method
                ? type.GetMethods(INSTANCE).First(m => m.GetBaseDefinition() == method.GetBaseDefinition())
                : called;
        }
    }

    /// <summary>
    ///     Knows what holds as the next turn of <paramref name="player"/> starts. What a model writes down
    ///     as the round goes on isn't known.
    /// </summary>
    private sealed class NextTurn(Player player) : ICallReader
    {
        private readonly AnyMoment round = new(player.Creature, null, true);

        public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
        {
            return arguments switch
            {
                [PlayerCombatState state] when method.Name == "get_TurnNumber" => new Call(
                    at.Look(state, method, () => state.TurnNumber + 1)
                ),
                // The game notes the amount again as each turn starts.
                [PowerModel power] when method.Name == "get_AmountOnTurnStart" && !Grows(power) => new Call(
                    at.Look(power, method, () => power.Amount)
                ),
                [AbstractModel model] when method.Name == "get_DynamicVars" && WrittenBy(model.GetType()).Vars =>
                    new Call(CodeTracer.Unknown),
                _ => round.Read(method, arguments, at),
            };
        }

        public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
        {
            return round.IsChanged(method, arguments, at);
        }

        public bool IsCurrent(FieldInfo field, object? holder, ITracePoint at)
        {
            return holder switch
            {
                CardPile or CombatHistory or PlayerCombatState => false,
                PowerModel power when field.Name == "_amount" => !Grows(power),
                AbstractModel model => WrittenBy(model.GetType()).Fields?.Contains(field) == false
                    && round.IsCurrent(field, holder, at),
                _ => round.IsCurrent(field, holder, at),
            };
        }

        public bool CanWrite(FieldInfo field)
        {
            return round.CanWrite(field);
        }

        public IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method)
        {
            return round.NotesOf(method);
        }

        private static bool Grows(PowerModel power)
        {
            return growing.Matches(power.GetType());
        }
    }
}
