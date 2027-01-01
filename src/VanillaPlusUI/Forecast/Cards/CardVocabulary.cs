using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

using Godot;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

using CardPlay = MegaCrit.Sts2.Core.Entities.Cards.CardPlay;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     Knows the game's commands, the calls that only show or play something, and which of the fight's
///     numbers still hold once the card has done something. The code of a command is never followed,
///     so one it doesn't know makes the card unreadable.
/// </summary>
/// <param name="card">
///     The card being played, or <see langword="null"/> to read code without looking at the fight.
/// </param>
/// <param name="again">
///     How something plays the card by itself, or <see langword="null"/> when its owner does.
/// </param>
internal sealed class CardVocabulary(CardModel? card, AutoPlayed? again = null) : ICallReader
{
    /// <summary>
    ///     Whether each command that the vocabulary doesn't name only shows something.
    /// </summary>
    private static readonly ConcurrentDictionary<MethodBase, bool> commandsForShow = new();

    /// <summary>
    ///     Whether each type only shows something. A trace asks about the type of every call it meets.
    /// </summary>
    private static readonly ConcurrentDictionary<Type, bool> onlyShowing = new();

    /// <summary>
    ///     The keywords of each card that a forecast has played, as they last were.
    /// </summary>
    private static readonly ConditionalWeakTable<CardModel, object?[]> keywords = new();

    /// <summary>
    ///     What only shows or plays something. The last two give new cards a number for the network, and tell
    ///     the screen that something changed.
    /// </summary>
    private static readonly HashSet<Type> showing =
    [
        typeof(VfxCmd), typeof(SfxCmd), typeof(Cmd), typeof(TalkCmd), typeof(ThinkCmd), typeof(NetCombatCardDb),
        typeof(CombatStateTracker),
    ];

    private static readonly string[] showingSpaces =
    [
        "Godot", "MegaCrit.Sts2.Core.Audio", "MegaCrit.Sts2.Core.Context", "MegaCrit.Sts2.Core.Helpers",
        "MegaCrit.Sts2.Core.Localization", "MegaCrit.Sts2.Core.Logging", "MegaCrit.Sts2.Core.Nodes",
        "MegaCrit.Sts2.Core.Saves", "MegaCrit.Sts2.Core.Settings",
    ];

    /// <summary>
    ///     What a model calls to move its icon or draw its number again.
    /// </summary>
    private static readonly HashSet<string> showingCalls =
    [
        "PlayPowerCardFlyVfx", nameof(DynamicVar.UpdateCardPreview), "Flash", "InvokeDisplayAmountChanged",
        nameof(MelodyCmd.PlayMelodyVfx), "StartPulsing", "StopPulsing", "set_Status",
        nameof(CreatureCmd.TriggerAnim), nameof(CardCmd.Preview), nameof(CardCmd.PreviewCardPileAdd),
        nameof(AbstractModel.InvokeExecutionFinished),
    ];

    // The game runs mods' code to answer these, which only the main thread may do. They are asked for
    // before the trace begins, so that it can run on any thread.
    private readonly object?[] enemiesAlive = card?.CombatState?.Enemies.Where(e => e.IsAlive).ToArray<object?>() ?? [];

    private readonly object?[] enemiesHittable
        = card?.CombatState is
            { } fight
            ? KnownAnswers.Keep(
                fight,
                nameof(fight.HittableEnemies),
                () => fight.HittableEnemies.ToArray<object?>()
            )
            : [];

    private readonly int energyToSpend = card is null ? 0 : EnergyFor(card);
    private readonly bool hasOsty = card?.Owner.IsOstyAlive == true;

    /// <summary>
    ///     Whether anything in the fight, or that the card brings into it, answers a power. Nobody has
    ///     looked while this is <see langword="null"/>.
    /// </summary>
    private bool? answersPowers;

    /// <summary>
    ///     Whether anything in the fight gives a power for an orb that is channelled or evoked. Nobody has
    ///     looked while this is <see langword="null"/>.
    /// </summary>
    private bool? orbsGivePowers;

    /// <summary>
    ///     What answers the card with the code being read, or <see langword="null"/> for the card's own.
    /// </summary>
    public AbstractModel? Answering
    {
        get => Moves.Answering;
        set => Moves.Answering = value;
    }

    /// <summary>
    ///     Every model that the game tells of what happens in the fight, in order.
    /// </summary>
    public object?[] Listeners { get; }
        = card?.CombatState is
            { } combat
            ? KnownAnswers.Keep(
                combat,
                nameof(Listeners),
                () => combat.RunState.IterateHookListeners(combat).ToArray<object?>()
            )
            : [];

    /// <summary>
    ///     What the code did to cards, and every hook it raises that its steps don't show.
    /// </summary>
    public CardMoves Moves { get; } = new(card);

    /// <summary>
    ///     What other mods may write down once the card has acted, or <see langword="null"/> when nobody
    ///     has looked.
    /// </summary>
    public AnswerNotes? Notes { get; init; }

    /// <summary>
    ///     What is paid for the card, or <see langword="null"/> when something may pay with more stars for
    ///     the energy that the card is short of.
    /// </summary>
    public ResourceInfo? Paid { get; } = card is null ? null : again is null ? PriceOf(card) : FreeOf(card);

    /// <summary>
    ///     Whether the card still costs what it does in the live fight.
    /// </summary>
    public bool CostHolds { get; set; } = true;

    /// <summary>
    ///     Whether the card has left its pile to be played.
    /// </summary>
    public bool Started { get; set; }

    /// <summary>
    ///     Whether the card has been played in full, and only what answers it is left.
    /// </summary>
    public bool Played { get; set; }

    /// <inheritdoc/>
    public Call? Read(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        Type type = method.DeclaringType!;

        // A mod can make the command that the game's own cards ask for.
        if (type == typeof(DamageCmd) || (type == typeof(AttackCommand) && method.IsConstructor))
            return new Call(new Attack(arguments[^1]));

        if (type == typeof(AttackCommand))
            return ReadAttack(method, arguments, at);

        // The game swaps the card for the one it is given, once the card is done.
        if (type == typeof(CardModel) && method.Name == "set_TransformIntoAfterPlay")
            Moves.Create();

        // Chance decides nothing when there is only one to pick from.
        if (type == typeof(Rng) && method.Name == nameof(Rng.NextItem) && arguments[^1] is object?[] and [var sole])
            return new Call(sole);

        CostHolds &= !ChangesCost(method);
        if ((card is null ? null : ReadKeywords(method, arguments, at)) is
            { } held)
            return held;

        if (ReadAnywhere(method, arguments, at) is
            { } shared)
            return shared;

        if (type == typeof(CardFactory) || type == typeof(CardSelectCmd))
            return new Call(CodeTracer.Unknown);

        // The pools depend on what the player has unlocked, and only ever offer cards or potions to pick from.
        if (type.IsAssignableTo(typeof(CardPoolModel)) || type.IsAssignableTo(typeof(PotionPoolModel)))
            return new Call(CodeTracer.Unknown);

        switch (method.Name)
        {
            case nameof(CardModel.CreateClone) or "CloneCard" when arguments[^1] is CardModel copied:
                return new Call(new Stub(copied.GetType()));

            // Another mod's patch asks whose a card is that the code has made.
            case "get_Owner" when type == typeof(CardModel)
                && arguments[0] is not CardModel
                && card?.CombatState?.Players is [var only]:
                return new Call(only);

            // The card's pile is the only thing that decides this, and it is one of the fight's throughout.
            case "get_CombatState" when arguments[0] is CardModel owned && card is not null:
                return new Call(owned.Owner.Creature.CombatState);

            // The game and CardReader both stop a card whose player dies, so whatever still runs finds them alive.
            case "get_IsAlive" or "get_IsDead" when card is not null && arguments[0] == card.Owner.Creature:
                return new Call(method.Name == "get_IsAlive" ? 1 : 0);

            case nameof(CombatHistoryEntry.HappenedThisTurn):
                return new Call(
                    arguments[0] is not CombatHistoryEntry entry || arguments[1] is not ICombatState now
                        ?
                        CodeTracer.Unknown
                        : entry.HappenedThisTurn(now)
                            ? 1
                            : 0
                );

            // The game keeps what it spent on X, which in the live fight is still to be spent.
            case "get_CapturedXValue" when arguments[0] is CardEnergyCost cost && cost == card?.EnergyCost:
                return new Call(energyToSpend);

            case "get_LastStarsSpent" when card is not null && arguments[0] == card:
                return new Call(Paid?.StarValue ?? CodeTracer.Unknown);

            // A card brings no Osty to a player who has none.
            case "get_Osty" when arguments[0] is Player keeper:
                return new Call(keeper.Osty);

            case nameof(CardEnergyCost.GetResolved) when arguments[0] is CardEnergyCost resolved
                && resolved == card?.EnergyCost:
                return new Call(CostHolds ? energyToSpend : CodeTracer.Unknown);

            case "get_Resources" when arguments[0] is CardPlay played && played.Card == card && Paid is null:
                return new Call(CodeTracer.Unknown);

            case nameof(ICombatState.IterateHookListeners) or "IterateCombatHookListeners":
                return new Call(at.Steps.Count > 0 || card is null ? CodeTracer.Unknown : Listeners);
        }

        // By now the game has written these down for this card, and the live fight hasn't.
        if (method.Name is "get_CardPlaysStarted" or "get_ResultPile"
            || (method is
                {
                    Name: "OfType", IsGenericMethod: true,
                }
                && IsWrittenFirst(method.GetGenericArguments()[0])))
            return new Call(CodeTracer.Unknown);

        if (method.Name == "get_HittableEnemies" && card is not null)
        {
            return new Call(
                at.Steps.Any(s => s is CardDamage || IsAnswered(s)) ? CardTarget.EveryEnemy : enemiesHittable
            );
        }

        if (type == typeof(CardPile) && method.Name == "get_Cards")
            return new Call(ReadPile(arguments[0] as CardPile));

        return type.Namespace == typeof(CreatureCmd).Namespace ? ReadCommand(method, arguments, at) : null;
    }

    /// <inheritdoc/>
    public bool IsChanged(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        // PatchReader asks about the patches behind the damage as each hit lands.
        return !(method.DeclaringType == typeof(CreatureCmd)
                && method.Name == nameof(CreatureCmd.Damage)
                && !OtherMods.IsPatched(method))
            && IsChanged(method, arguments, card, at);
    }

    /// <inheritdoc/>
    public bool IsCurrent(FieldInfo field, object? holder, ITracePoint at)
    {
        // Without a card this never looks at the fight, but a creature stays who it is for good.
        if (card is null)
            return field.Name is "<Side>k__BackingField" or "<Player>k__BackingField";

        // The forecast runs the stages apart from the trace, so it never sees what they write.
        // Most code reads the fight before it takes any step.
        bool acted = at.Steps.Count > 0;
        if (acted && ModelCode.IsWrittenByStage(field))
            return false;

        bool answered = acted && at.Steps.Any(IsAnswered);
        bool damaged = answered || (acted && at.Steps.Any(s => s is CardDamage or CardMaxHp));

        return holder switch
        {
            Creature creature => field.Name switch
            {
                "_currentHp" or "_maxHp" => !damaged,
                "_block" => !damaged && !(acted && at.Steps.Any(s => s is CardBlock)),
                "_powers" => !(acted && at.Steps.Any(s => s is CardPower || MayHit(s, creature))),
                _ => true,
            },
            PowerModel power => !(acted && MayChange(at.Steps, power))
                || field.Name is "_owner" or "_applier" or "_target" or "_dynamicVars" or "_internalData",
            CombatHistory => !acted && !Played,
            CardPile => field.Name != "_cards",
            // The card's cost is still to pay in the live fight.
            PlayerCombatState => field.Name is not ("_energy" or "_stars"),
            // What an orb has charged or spent, and what a player holds, is in the ledger alone by then.
            OrbQueue or OrbModel => field.DeclaringType!.IsAssignableFrom(typeof(OrbModel))
                || !(acted && at.Steps.Any(s => s is CardOrbs or EarlierChanges)),
            CombatState => !damaged || field.Name is not ("_enemies" or "_allies"),
            _ => !(answered && (Notes?.MayBeIn(field) ?? ReactionReader.MayNoteAnAnswer(field))),
        };
    }

    /// <inheritdoc/>
    public bool CanWrite(FieldInfo field)
    {
        return CanKeep(field) && !field.DeclaringType!.IsAssignableTo(typeof(MonsterModel));
    }

    /// <inheritdoc/>
    public IReadOnlyCollection<FieldInfo>? NotesOf(MethodBase method)
    {
        return OtherMods.NotesOf(method);
    }

    /// <inheritdoc/>
    public bool IsUnset(FieldInfo scope, ITracePoint at)
    {
        return OtherMods.IsUnset(scope, card?.CombatState, true, at);
    }

    /// <summary>
    ///     Whether <paramref name="step"/> evokes an orb, or gives a power that something may answer. Either
    ///     can change the HP and the block of anyone, as what came before the card may have.
    /// </summary>
    public bool IsAnswered(object step)
    {
        return step is CardOrbs or EarlierChanges
            || step is CardPower
            && (answersPowers ??= Listeners.OfType<AbstractModel>().Any(ReactionReader.AnswersPowers));
    }

    private bool OrbsGivePowers()
    {
        return orbsGivePowers
            ??= Listeners.OfType<AbstractModel>().Any(l => ReactionReader.GivesForOrbs(l.GetType()));
    }

    /// <summary>
    ///     Whether another mod changes what a call does, where the game doesn't answer it itself.
    ///     <paramref name="card"/> is the card being played, if there is one, and <paramref name="about"/>
    ///     the creature to ask about when the call names none.
    /// </summary>
    public static bool IsChanged(
        MethodBase method,
        IReadOnlyList<object?> arguments,
        CardModel? card,
        ITracePoint at,
        Creature? about = null
    )
    {
        return !IsAsked(method, arguments) && OtherMods.Change(method, arguments, card, at, about);
    }

    /// <summary>
    ///     Reads a call that only shows something or changes what a card costs, or whose answer is the
    ///     same throughout a fight, whatever code makes it.
    /// </summary>
    public static Call? ReadAnywhere(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        Type type = method.DeclaringType!;
        if (OnlyShows(method) || ChangesCost(method) || type == typeof(Rng))
            return new Call(CodeTracer.Unknown);

        // Few calls look at the fight here, and what the lambdas in these methods hold is only made for those.
        if (method.Name is "get_Relics" or "get_Modifiers" or "get_CurrentRoom" or "get_Tags"
            && LookUp(method, arguments, at) is
                { } found)
            return found;

        if (type == typeof(CombatManager) && method.IsSpecialName)
        {
            return method.Name switch
            {
                "get_IsInProgress" => new Call(1),
                "get_IsOverOrEnding" or "get_IsEnding" or "get_IsPaused" => new Call(0),
                _ => null,
            };
        }

        if (IsAsked(method, arguments))
            return Ask(method, arguments, at);

        if (method.Name == "CreateCard" && method.IsGenericMethod)
            return new Call(new Stub(method.GetGenericArguments()[0]));

        return type == typeof(DynamicVarSet) && method.IsSpecialName && arguments.All(a => a is DynamicVarSet or string)
            ? ReadVar(method, arguments, at)
            : null;
    }

    /// <summary>
    ///     Asks for the keywords of <paramref name="card"/>, as it is about to be read. Every listener has a
    ///     say in them, so only the main thread may call it.
    /// </summary>
    public static void NoteKeywords(CardModel card)
    {
        keywords.AddOrUpdate(card, card.Keywords.Select(k => (object?)(int)k).ToArray());
    }

    /// <summary>
    ///     Reads the keywords of the card that is played, or returns <see langword="null"/> once the code may
    ///     have changed them.
    /// </summary>
    public static Call? ReadKeywords(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return method.Name == "get_Keywords"
            && arguments is [CardModel held]
            && keywords.TryGetValue(held, out _)
            && !at.Memory.Keys.Any(k => k.Name is FieldInfo
                {
                    Name: "_keywords",
                }
            )
            && !GivesKeywords(at.Steps)
                ? new Call(at.LookAll(() => keywords.TryGetValue(held, out object?[]? now) ? now : []))
                : null;
    }

    /// <summary>
    ///     Whether any of <paramref name="steps"/> gives a power that changes the keywords of cards.
    /// </summary>
    public static bool GivesKeywords(IEnumerable<object> steps)
    {
        return steps
            .OfType<CardPower>()
            .Any(p => ModelCode.Answers(
                    PowerKeys.ModelOf(p.PowerId).GetType(),
                    nameof(AbstractModel.TryModifyKeywordsInCombat)
                )
            );
    }

    /// <summary>
    ///     Reads what stays the same throughout a round. A round doesn't give a player a relic or
    ///     take one away, change the rules of the run, or leave the room.
    /// </summary>
    private static Call? LookUp(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return method.Name switch
        {
            "get_Relics" when arguments is [Player collector] => new Call(at.LookAll(() => collector.Relics)),
            "get_Modifiers" when arguments is [IRunState run] => new Call(at.LookAll(() => run.Modifiers)),
            "get_CurrentRoom" when arguments is [IRunState run] => new Call(
                at.Look(run, method, () => run.CurrentRoom)
            ),
            // Some cards make a new list each time they are asked.
            "get_Tags" when arguments is [CardModel tagged] => new Call(
                at.LookAll(() => tagged.Tags.Select(t => (object?)(int)t))
            ),
            _ => null,
        };
    }

    /// <summary>
    ///     Has the game itself answer a call that it <see cref="IsAsked"/>.
    /// </summary>
    private static Call Ask(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return new Call(
            arguments is [int pile, Player player]
                ? at.Look(player, (method, pile), () => CardPile.Get((PileType)pile, player))
                : at.Look(arguments[0]!, method, () => SystemCalls.Plain(method.Invoke(arguments[0], null)))
        );
    }

    /// <summary>
    ///     Reads a var of a model, which stays the same object for as long as the model does.
    /// </summary>
    private static Call ReadVar(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        return new Call(
            at.Look(
                arguments[0]!,
                (method, arguments.ElementAtOrDefault(1)),
                () => method.Invoke(arguments[0], arguments.Skip(1).ToArray())
            )
        );
    }

    /// <summary>
    ///     Whether the game itself can say which piles a player has, or what kind of card a live one is. A
    ///     round changes neither, and the answer holds whatever another mod changes in the method.
    /// </summary>
    private static bool IsAsked(MethodBase method, IReadOnlyList<object?> arguments)
    {
        return method.Name switch
        {
            nameof(CardPile.Get) => method.DeclaringType == typeof(CardPile) && arguments is [int, Player],
            "get_AllPiles" => arguments is [PlayerCombatState],
            "get_Type" or "get_Tags" or "get_Rarity" or "get_TargetType" => arguments is [CardModel],
            _ => false,
        };
    }

    /// <summary>
    ///     Whether <paramref name="field"/> is something a model writes down for itself, and not part of
    ///     the fight that only a command may change.
    /// </summary>
    public static bool CanKeep(FieldInfo field)
    {
        Type type = field.DeclaringType!;
        return field.IsStatic
            ? type.Assembly != typeof(CardModel).Assembly
            : field.Name != "_amount"
            && !type.IsAssignableTo(typeof(Creature))
            && !type.IsAssignableTo(typeof(OrbModel))
            && type != typeof(CombatState)
            && type != typeof(PlayerCombatState)
            && type != typeof(CardPile);
    }

    /// <summary>
    ///     Whether <paramref name="steps"/> may change <paramref name="power"/>. A power that they give does
    ///     when it is the same one, and <see cref="ArtifactPower"/> goes down for a debuff. Anything may when
    ///     something answers the power that they give.
    /// </summary>
    private bool MayChange(IEnumerable<object> steps, PowerModel power)
    {
        return steps.Any(s => s is CardPower given
            ? power is ArtifactPower || IsAnswered(s) || GivenBy(given).Any(g => g.GetType() == power.GetType())
            : MayHit(s, power.Owner)
        );
    }

    /// <summary>
    ///     Returns the power that <paramref name="step"/> gives, and then the one that it gives for a time,
    ///     if any.
    /// </summary>
    public static IEnumerable<PowerModel> GivenBy(CardPower step)
    {
        PowerModel given = PowerKeys.ModelOf(step.PowerId);
        return given is ITemporaryPower lent ? [given, lent.InternallyAppliedPower] : [given];
    }

    /// <summary>
    ///     Whether <paramref name="step"/> may damage <paramref name="creature"/>, which can use up its
    ///     stacks or take all its powers with it when it dies. An evoked orb can hit any enemy, and the orbs
    ///     may have something give anyone a power. What came before the card may have done either.
    /// </summary>
    private bool MayHit(object step, Creature creature)
    {
        return step is EarlierChanges
            || (step is CardOrbs && (creature.IsEnemy || OrbsGivePowers()))
            || step is CardDamage
            {
                Target: var target,
            }
            && (target is CardTarget.One one ? one.Id == CreatureMap.TryIdOf(creature) : creature.IsEnemy);
    }

    /// <summary>
    ///     Reads a pile as it is while the card is in play, before any card has moved.
    /// </summary>
    private object ReadPile(CardPile? pile)
    {
        return pile is null || card is null || Moves.MovesCards || Played || again?.HasSamePiles == false
            ? CodeTracer.Unknown :
            !Started ? pile.Cards.ToArray<object?>() :
            pile.Type == PileType.Play ? pile.Cards.Append(card).ToArray<object?>() :
            pile.Cards.Where(c => c != card).ToArray<object?>();
    }

    private Call? ReadAttack(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        if (arguments[0] is not Attack attack)
        {
            return method.Name switch
            {
                "get_ModelSource" => new Call(card ?? CodeTracer.Unknown),
                // One the code didn't make is asked only what it was made with.
                _ => method.IsSpecialName ? null : Call.Unreadable,
            };
        }

        // Another mod's patch can ask before the attack lands.
        if (method.IsSpecialName && method.Name.StartsWith("get_", StringComparison.Ordinal))
        {
            return new Call(
                method.Name switch
                {
                    "get_ModelSource" => card,
                    "get_Attacker" => attack.Dealer ?? card?.Owner.Creature,
                    _ => CodeTracer.Unknown,
                }
            );
        }

        Attack? next = method.Name switch
        {
            nameof(AttackCommand.FromCard) when arguments[1] == card => attack with { FromCard = true },
            nameof(AttackCommand.FromOsty) when arguments[1] is Creature osty && arguments[2] == card => attack with
            {
                FromCard = true, Dealer = osty,
            },
            nameof(AttackCommand.Targeting) when arguments[1] is Creature target => attack with { Target = target },
            nameof(AttackCommand.TargetingAllOpponents) => attack with { Target = CardTarget.EveryEnemy },
            nameof(AttackCommand.TargetingRandomOpponents) when arguments[2] is 1 => attack with
            {
                Target = CardTarget.RandomEnemy,
            },
            nameof(AttackCommand.WithHitCount) => attack with { Hits = arguments[1] },
            nameof(AttackCommand.Unpowered) => attack with { Props = attack.Props | ValueProp.Unpowered },
            // The tracer has already shown that the code these are given does nothing to the fight.
            nameof(AttackCommand.BeforeDamage) or nameof(AttackCommand.AfterAttackerAnim)
                or nameof(AttackCommand.OnlyPlayAnimOnce) or nameof(AttackCommand.SpawningHitVfxOnEachCreature)
                or nameof(AttackCommand.WithAttackerAnim) or nameof(AttackCommand.WithNoAttackerAnim)
                or nameof(AttackCommand.WithAttackerFx) or nameof(AttackCommand.WithWaitBeforeHit)
                or nameof(AttackCommand.WithHitFx) or nameof(AttackCommand.WithHitVfxSpawnedAtBase)
                or nameof(AttackCommand.WithHitVfxNode) => attack,
            _ => null,
        };

        if (next is not null)
            return new Call(next, null, true);

        return method.Name == nameof(AttackCommand.Execute)
            && attack is
            {
                FromCard: true, Target: not null,
            }
            && Hit(attack, at) is
                { } hit
                ? new Call(CodeTracer.Unknown, [hit])
                : Call.Unreadable;
    }

    private CardDamage? Hit(Attack attack, ITracePoint at)
    {
        object? amount = attack.Amount;

        // The game works out a calculated var at every hit, from what the hits before it left.
        if (amount is CalculatedVar calculated && attack.Hits is 1 && !Equals(attack.Target, CardTarget.RandomEnemy))
        {
            Creature? single = attack.Target as Creature ?? (enemiesAlive is [Creature only] ? only : null);
            MethodInfo calculate = typeof(CalculatedVar).GetMethod(nameof(CalculatedVar.Calculate))!;
            amount = at.Follow(calculate, [calculated, single])?.Result;
        }

        return Command.Whole(amount) is
                { } damage
            && attack.Hits is int hits
            && Command.FlagsOf((int)attack.Props) is
                { } flags
                ? new CardDamage(Command.TargetOf(attack.Target!), damage, hits, flags)
                {
                    Dealer = CreatureMap.TryIdOf(attack.Dealer),
                }
                : null;
    }

    private Call ReadCommand(MethodBase method, IReadOnlyList<object?> arguments, ITracePoint at)
    {
        Command command = new(method, arguments, at);

        switch (method.DeclaringType!.Name, method.Name)
        {
            // Energy and stars change nothing in the round by themselves.
            case (nameof(PlayerCmd), nameof(PlayerCmd.GainEnergy) or nameof(PlayerCmd.SetEnergy)):
                Moves.Raised.Add(nameof(AbstractModel.AfterModifyingEnergyGain));
                return new Call(CodeTracer.Unknown);

            case (nameof(PlayerCmd), nameof(PlayerCmd.GainStars) or nameof(PlayerCmd.SetStars)):
                Moves.Raised.Add(nameof(AbstractModel.AfterStarsGained));
                return new Call(CodeTracer.Unknown);

            case (nameof(PlayerCmd), nameof(PlayerCmd.LoseEnergy) or nameof(PlayerCmd.LoseStars)):
            case (nameof(OrbCmd), nameof(OrbCmd.AddSlots)) when card is null:
                return new Call(CodeTracer.Unknown);

            case (nameof(PlayerCmd), nameof(PlayerCmd.GainGold) or nameof(PlayerCmd.LoseGold)):
                Moves.Raised.Add(nameof(AbstractModel.AfterGoldGained));
                return new Call(CodeTracer.Unknown);

            case (nameof(OrbCmd), _) when card is not null
                && OrbCalls.Read(method, command) is
                    { } orbs:
                return new Call(CodeTracer.Unknown, [new CardOrbs(orbs)]);

            case (nameof(ForgeCmd), nameof(ForgeCmd.Forge)):
                Moves.Create();
                Moves.Raised.Add(nameof(AbstractModel.AfterForge));
                return new Call(CodeTracer.Unknown);

            // A power that takes itself away matters only when the forecast would keep asking it something.
            case (nameof(PowerCmd), nameof(PowerCmd.Remove)) when command["power"] is
                    { } gone
                && (gone is Stub made ? made.Type : (gone as PowerModel)?.GetType()) is
                { } power
                && !ModelCode.HasStages(power)
                && !ModelCode.Answers(power, nameof(PowerModel.AfterRemoved)):
                return new Call(CodeTracer.Unknown);

            case (nameof(CardPileCmd) or nameof(CardCmd), _):
                return Moves.Read(command) ? new Call(CodeTracer.Unknown) : Call.Unreadable;

            default:
                return card is not null
                    && ReadChange(method, command) is
                        { } steps
                        ? new Call(CodeTracer.Unknown, steps)
                        : IsForShow(method)
                            ? new Call(CodeTracer.Unknown)
                            : Call.Unreadable;
        }
    }

    /// <summary>
    ///     Whether the code of a command changes nothing in the fight, and tells nobody but the screen.
    /// </summary>
    private static bool IsForShow(MethodBase method)
    {
        return commandsForShow.GetOrAdd(
            method,
            static m => m is MethodInfo command
                && command.ReturnType == typeof(void)
                && !OtherMods.ActsOnGame(m, Instruction.Read(m))
        );
    }

    /// <summary>
    ///     Reads a command that changes HP, block, or powers into steps, one for each creature it names.
    /// </summary>
    private IReadOnlyList<CardStep>? ReadChange(MethodBase method, Command command)
    {
        Creature owner = card!.Owner.Creature;
        object? source = command["cardSource"];
        bool isKnown = source is null || source == card;
        decimal? amount = command.Amount;
        DamageFlags? flags = command.Flags;

        switch (method.Name)
        {
            case nameof(CreatureCmd.GainBlock) when amount is not null
                && flags is not null
                && command["cardPlay"] is null or CardPlay:
                bool played = command["cardPlay"] is not null;
                return Each(t => new CardBlock(t, amount.Value, flags.Value) { FromCard = played });

            // Without a dealer of its own, the damage comes from the card's owner.
            case nameof(CreatureCmd.Damage) when amount is not null
                && flags is not null
                && isKnown
                && (command.Has("dealer") ? command["dealer"] == owner : source is not null):
                return Each(t => new CardDamage(t, amount.Value, 1, flags.Value) { FromCard = source is not null });

            // A rule of the run can hurt somebody with nobody behind it.
            case nameof(CreatureCmd.Damage) when amount is not null
                && flags is not null
                && source is null
                && command.Has("dealer")
                && command["dealer"] is null
                && Answering is
                    { } answering
                && answering.Id != card.Id:
                return Each(t => new CardDamage(t, amount.Value, 1, flags.Value)
                    {
                        FromCard = false, Source = answering.Id.ToString(),
                    }
                );

            case nameof(CreatureCmd.GainMaxHp) when amount is not null:
                return Each(t => new CardMaxHp(t, (int)amount));

            case nameof(PowerCmd.Apply) when method.IsGenericMethod
                && amount is not null
                && isKnown
                && command["applier"] is var giver
                && (giver is null || giver == owner)
                && PowerKeys.ModelOf(method.GetGenericArguments()[0]) is
                    { } power
                && Holder(command["target"] ?? command["targets"]) is var holder
                && (ModelCode.CanForecast(power, holder) || ReactionReader.FollowsOrbs(power, holder)):
                if (ReactionReader.AnswersPowers(power.GetType()))
                    answersPowers = true;

                return Each(t => new CardPower(t, PowerKeys.Of(power), (int)amount)
                    {
                        FromCard = source is not null, Applier = CreatureMap.TryIdOf(giver as Creature),
                    }
                );

            case nameof(OstyCmd.Summon) when amount is not null
                && command["summoner"] == card.Owner
                && hasOsty
                && card.Owner.Osty is
                    { } osty:
                Moves.Raised.Add(nameof(AbstractModel.ModifySummonAmount));
                Moves.Raised.Add(nameof(AbstractModel.AfterSummon));
                return [new CardMaxHp(CreatureMap.IdOf(osty), (int)amount)];

            default:
                return null;
        }

        IReadOnlyList<CardStep>? Each(Func<CardTarget, CardStep> step)
        {
            return command.Targets.Count == 0 ? null : command.Targets.Select(step).ToList();
        }
    }

    /// <summary>
    ///     Returns a creature on the side of those a command names.
    /// </summary>
    private Creature Holder(object? targets)
    {
        return targets as Creature
            ?? (targets as IEnumerable<object?>)?.OfType<Creature>().FirstOrDefault() ?? card!.CombatState!.Enemies[0];
    }

    /// <summary>
    ///     Whether the history holds an entry of this kind for the card before its code runs.
    /// </summary>
    private static bool IsWrittenFirst(Type entry)
    {
        return entry.IsAssignableFrom(typeof(CardPlayStartedEntry))
            || entry == typeof(EnergySpentEntry)
            || entry == typeof(StarsModifiedEntry);
    }

    /// <summary>
    ///     Returns the energy that <paramref name="card"/> takes, in which every listener has a say.
    /// </summary>
    private static int EnergyFor(CardModel card)
    {
        return card.CombatState is
            { } combat
            ? KnownAnswers.Keep(combat, (nameof(EnergyFor), card), () => card.EnergyCost.GetAmountToSpend())
            : card.EnergyCost.GetAmountToSpend();
    }

    /// <summary>
    ///     Returns what the game takes for <paramref name="card"/>, or <see langword="null"/> when its owner
    ///     is short of energy.
    /// </summary>
    private static ResourceInfo? PriceOf(CardModel card)
    {
        int energy = EnergyFor(card);
        int stars = Math.Max(0, card.GetStarCostWithModifiers());
        return energy > card.Owner.PlayerCombatState!.Energy
            ? null
            : new ResourceInfo
            {
                EnergySpent = energy,
                EnergyValue = energy,
                StarsSpent = stars,
                StarValue = stars,
            };
    }

    /// <summary>
    ///     Returns what the game notes for <paramref name="card"/> when it plays itself, which takes
    ///     nothing. One that costs X goes by all that its owner has left.
    /// </summary>
    private static ResourceInfo FreeOf(CardModel card)
    {
        return new ResourceInfo
        {
            EnergySpent = 0,
            EnergyValue = EnergyFor(card),
            StarsSpent = 0,
            StarValue = Math.Max(0, card.GetStarCostWithModifiers()),
        };
    }

    /// <summary>
    ///     Whether the call changes only what a card costs, which nothing in the round reads once the card
    ///     is paid for.
    /// </summary>
    private static bool ChangesCost(MethodBase method)
    {
        return (method.DeclaringType == typeof(CardEnergyCost)
                && (method.Name.StartsWith("Set", StringComparison.Ordinal)
                    || method.Name.StartsWith("Add", StringComparison.Ordinal)))
            || (method.DeclaringType == typeof(CardModel)
                && method.Name.StartsWith("SetStarCost", StringComparison.Ordinal));
    }

    /// <summary>
    ///     Whether a call to <paramref name="method"/> only shows or plays something.
    /// </summary>
    public static bool OnlyShows(MethodBase method)
    {
        Type type = method.DeclaringType!;
        return OnlyShows(type)
            || (showingCalls.Contains(method.Name)
                && (type.IsAssignableTo(typeof(AbstractModel))
                    || type.IsAssignableTo(typeof(DynamicVar))
                    || type == typeof(CardCmd)
                    || type == typeof(MelodyCmd)
                    || type == typeof(CreatureCmd)));
    }

    /// <inheritdoc cref="OnlyShows(MethodBase)"/>
    public static bool OnlyShows(Type type)
    {
        return onlyShowing.GetOrAdd(
            type,
            static t =>
            {
                string space = t.Namespace ?? "";
                return showing.Contains(t)
                    || t.IsAssignableTo(typeof(Node))
                    || (space != typeof(DynamicVar).Namespace
                        && showingSpaces.Any(s => space == s || space.StartsWith(s + ".", StringComparison.Ordinal)));
            }
        );
    }

    /// <summary>
    ///     An attack command as the card's code builds it up.
    /// </summary>
    private sealed record Attack(object? Amount)
    {
        /// <summary>
        ///     How many times it hits, which may be unknown.
        /// </summary>
        public object? Hits { get; init; } = 1;

        /// <summary>How block and modifiers treat the hits.</summary>
        public ValueProp Props { get; init; } = ValueProp.Move;

        /// <summary>
        ///     A creature, or one of the groups in <see cref="CardTarget"/>.
        /// </summary>
        public object? Target { get; init; }

        /// <summary>
        ///     Who deals the damage, or <see langword="null"/> for the card's owner.
        /// </summary>
        public Creature? Dealer { get; init; }

        /// <summary>
        ///     Whether the code has said that the card makes the attack.
        /// </summary>
        public bool FromCard { get; init; }
    }
}
