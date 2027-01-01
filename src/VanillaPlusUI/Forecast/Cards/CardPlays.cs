using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

using CardPlay = VanillaPlusUI.Core.Cards.CardPlay;
using GamePlay = MegaCrit.Sts2.Core.Entities.Cards.CardPlay;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     Reads what playing one card now would do, from its own code and from that of everything that
///     answers it, in the order the game runs them. The card can't be read when any of it does
///     something the forecast doesn't know.
/// </summary>
internal sealed class CardPlays
{
    private static readonly string[] before =
    [
        nameof(AbstractModel.ModifyCardPlayCount), nameof(AbstractModel.BeforeCardPlayed),
    ];

    private static readonly string[] after =
    [
        nameof(AbstractModel.AfterCardPlayed), nameof(AbstractModel.AfterCardPlayedLate),
    ];

    /// <summary>
    ///     The hooks the game runs somewhere during every card.
    /// </summary>
    private static readonly string[] always =
    [
        nameof(AbstractModel.AfterCardChangedPiles), nameof(AbstractModel.AfterCardChangedPilesLate),
    ];

    private static readonly string[] damaging =
    [
        nameof(AbstractModel.ModifyAttackHitCount), nameof(AbstractModel.AfterModifyingDamageAmount),
        nameof(AbstractModel.AfterModifyingHpLostBeforeOsty), nameof(AbstractModel.AfterModifyingHpLostAfterOsty),
        nameof(AbstractModel.BeforeDamageReceived), nameof(AbstractModel.AfterBlockBroken),
        nameof(AbstractModel.AfterCurrentHpChanged), nameof(AbstractModel.AfterDamageGiven),
        nameof(AbstractModel.AfterDamageReceived), nameof(AbstractModel.AfterDamageReceivedLate),
    ];

    /// <summary>
    ///     The hooks that come once for each attack, whatever it hits.
    /// </summary>
    private static readonly string[] attacking =
    [
        nameof(AbstractModel.BeforeAttack), nameof(AbstractModel.AfterAttack),
    ];

    /// <summary>
    ///     The hooks that can send a hit to another creature.
    /// </summary>
    private static readonly string[] passingOn =
    [
        nameof(AbstractModel.ModifyPreBlockDamageTarget), nameof(AbstractModel.ModifyUnblockedDamageTarget),
    ];

    private static readonly string[] blocking =
    [
        nameof(AbstractModel.BeforeBlockGained), nameof(AbstractModel.AfterModifyingBlockAmount),
        nameof(AbstractModel.AfterBlockGained),
    ];

    private static readonly string[] empowering =
    [
        nameof(AbstractModel.BeforePowerAmountChanged), nameof(AbstractModel.AfterModifyingPowerAmountGiven),
        nameof(AbstractModel.AfterModifyingPowerAmountReceived), nameof(AbstractModel.AfterPowerAmountChanged),
    ];

    /// <summary>
    ///     What the log says of a card that another mod plays in its own way.
    /// </summary>
    private const string HOW_IT_PLAYS = "how the game plays any card";

    /// <summary>
    ///     The method that says where a card goes once it is played.
    /// </summary>
    private const string HOW_IT_ENDS = "GetResultLocationForCardPlay";

    private readonly CardModel card;
    private readonly ICombatState combat;
    private readonly bool exhausts;
    private readonly IReadOnlyList<AbstractModel> listeners;
    private readonly GamePlay play;

    /// <summary>
    ///     What may send the played card somewhere other than its usual pile.
    /// </summary>
    private readonly List<AbstractModel> redirecting = [];

    /// <summary>
    ///     Where the card goes once it is played, unless something redirects it, or
    ///     <see langword="null"/> when the card has a rule of its own for that.
    /// </summary>
    private readonly CardLocation? usual;

    private readonly CardVocabulary vocabulary;

    /// <summary>
    ///     The attack that the card makes, or <see langword="null"/> when it makes another number of them.
    /// </summary>
    private CardDamage? attack;

    /// <summary>
    ///     Who deals all the damage while the card is played, or <see langword="null"/> when that isn't
    ///     sure.
    /// </summary>
    private Creature? dealer;

    /// <summary>
    ///     What everything has written down by the time the card does anything, and once it has done all.
    /// </summary>
    private IReadOnlyList<Trace> during = [];

    /// <summary>
    ///     What the card and everything that answers it do, or <see langword="null"/> when that can't be
    ///     read.
    /// </summary>
    private Trace? played;

    /// <summary>
    ///     Who takes all the damage while the card is played, which can be any of the enemies, or
    ///     <see langword="null"/> when that isn't sure.
    /// </summary>
    private object? struck;

    /// <summary>
    ///     Where the card goes once it is played, unless something redirects it, or
    ///     <see langword="null"/> when that can't be read.
    /// </summary>
    private PileType? pile;

    private CodeTracer tracer;

    /// <summary>
    ///     Asks the game for what runs its code or a mod's, which only the main thread may do.
    /// </summary>
    private CardPlays(CardModel card, Creature? target, ICombatState combat, AnswerNotes notes)
    {
        this.card = card;
        this.combat = combat;
        CardVocabulary.NoteKeywords(card);
        exhausts = card.Keywords.Contains(CardKeyword.Exhaust);
        usual = AccessTools.Method(card.GetType(), HOW_IT_ENDS).DeclaringType == typeof(CardModel)
            ? new CardLocation(card.Owner, UsualPile(), CardPilePosition.Bottom)
            : null;
        vocabulary = new CardVocabulary(card) { Notes = notes };
        listeners = vocabulary.Listeners.Cast<AbstractModel>().ToList();
        tracer = new CodeTracer(vocabulary);
        play = new GamePlay
        {
            Card = card,
            Player = card.Owner,
            Target = target,
            ResultPile = default(PileType),
            Resources = vocabulary.Paid ?? default(ResourceInfo),
            IsAutoPlay = false,
            PlayIndex = 0,
            PlayCount = 1,
        };
    }

    /// <summary>
    ///     Reads <paramref name="card"/> as its owner would play it on <paramref name="target"/>. Inside
    ///     <see cref="KnownAnswers.TryWith"/> it returns <see langword="null"/> while the background
    ///     thread is still to do so.
    /// </summary>
    public static PlayedCard? Read(CardModel card, Creature? target, ICombatState combat)
    {
        // Every listener has a say in whether a creature can be hit, so a card that has been read isn't asked about.
        if (!KnownAnswers.TryGetForNow(combat, nameof(CardPlays), (card, target), out CardPlays? read))
        {
            if (card.GetEnchantedReplayCount() == 0
                && combat.Creatures.Where(c => c.IsAlive).All(c => CanBeHit(c, combat)))
            {
                AnswerNotes notes = AnswerNotes.In(combat);
                if (notes.AreComing)
                    return null;

                CardPlays asked = new(card, target, combat, notes);
                read = KnownAnswers.GetForNow(combat, nameof(CardPlays), (card, target), null, asked.Follow);
                if (read is null)
                    return null;
            }
            else
            {
                ForecastLog.ReadsCard();
                ForecastLog.Stops("a card that plays more than once, or a creature that can't be hit");
            }
        }

        Trace? trace = read?.Settle();
        return new PlayedCard(
            card,
            new CardPlay(
                card.Id.ToString(),
                CreatureMap.IdOf(card.Owner.Creature),
                trace?.Steps.Cast<CardStep>().ToList()
            )
        )
        {
            InDoubt = trace is null ? Trace.Empty : read!.DoubtsOf(trace),
            Returns = read?.pile == PileType.Hand,
        };
    }

    /// <summary>
    ///     Returns each field that <paramref name="played"/> has written to, or that a rule or a relic may
    ///     write to while its orbs and the answers to its powers change the fight, as unknown.
    /// </summary>
    private Trace DoubtsOf(Trace played)
    {
        Trace doubts = Trace.Empty.Or(played);
        return vocabulary.Notes is
                { } notes
            && played.Steps.Any(vocabulary.IsAnswered)
                ? doubts.Or(notes.Written)
                : doubts;
    }

    /// <summary>
    ///     Whether <paramref name="creature"/> can be hit, in which every listener in
    ///     <paramref name="combat"/> has a say.
    /// </summary>
    public static bool CanBeHit(Creature creature, ICombatState combat)
    {
        return KnownAnswers.Keep(combat, (nameof(CanBeHit), creature), () => creature.IsHittable);
    }

    /// <summary>
    ///     Follows the card and what answers it, on any thread, and notes what that finds in
    ///     <paramref name="reads"/>.
    /// </summary>
    private CardPlays Follow(Reads reads)
    {
        ForecastLog.ReadsCard();
        tracer = new CodeTracer(vocabulary, reads);
        played = Follow();
        return this;
    }

    /// <summary>
    ///     Returns what the card does, or <see langword="null"/> when that can't be read or something else
    ///     in the fight leaves it open. This asks the game, so only the main thread may call it, and as
    ///     often as it likes.
    /// </summary>
    private Trace? Settle()
    {
        if (played is null)
            return null;

        ForecastLog.ReadsCard();
        tracer = new CodeTracer(vocabulary);
        List<string> raised = [.. vocabulary.Moves.Raised];
        // The others can come to more doubts.
        string? open = MissesChanges(played) ? "a number that rests on what the card changes" :
            GivesAnAnswer(played) ? "a power from the card that may answer the card itself" :
            HiddenTurnEffect(played) is
                { } hidden ? $"the end of the turn, because of {hidden}" :
            vocabulary.Moves.AreInDoubt ? "a card it moves that may act by itself" : null;
        vocabulary.Moves.Raised.IntersectWith(raised);
        if (open is null)
            return played;

        ForecastLog.Stops(open);
        return null;
    }

    /// <summary>
    ///     Returns the pile that the card goes to by its own rule, or by the game's when it has none. This
    ///     is <see langword="null"/> when that can't be read.
    /// </summary>
    private PileType? OwnPile()
    {
        return usual?.pileType
            ?? (tracer.FieldOfResult(
                AccessTools.Method(card.GetType(), HOW_IT_ENDS),
                [card],
                AccessTools.Field(typeof(CardLocation), nameof(CardLocation.pileType))
            ) is int known
                ? (PileType)known
                : null);
    }

    private Trace? Follow()
    {
        if (GameplayMods.Any && IsPlayChanged())
        {
            ForecastLog.Stops(HOW_IT_PLAYS);
            return null;
        }

        ForecastLog.ReadsCard();
        pile = OwnPile();
        vocabulary.Started = true;
        redirecting.AddRange(listeners.Where(Redirects));
        Trace? trace = OtherMods.NotesOnPlay(card, ArgumentsFor, tracer.GoOn(Trace.Empty));
        trace = Answers([nameof(AbstractModel.AfterEnergySpent)], trace, listeners);
        if (vocabulary.Paid is not
            {
                StarsSpent: 0,
            })
            trace = Answers([nameof(AbstractModel.AfterStarsSpent)], trace, listeners);

        // The game tells only what changed where the card goes.
        trace = Answers([nameof(AbstractModel.AfterModifyingCardPlayResultLocation)], trace, redirecting);
        trace = Answers(before, trace, listeners);
        Trace? started = trace;
        vocabulary.CostHolds = false;
        trace = PlayOut(trace);
        vocabulary.Played = true;

        // What answers the parts of the card may or may not have happened by the time the card is done.
        int own = trace?.Steps.Count ?? 0;
        attack = OnlyAttackOf(trace);
        trace = AfterAttack(started, Notes(AroundAttack(nameof(AbstractModel.BeforeAttack), trace)));
        during = trace is null ? [] : [started!, trace];
        int raised = vocabulary.Moves.Raised.Count;
        trace = Answers(after, trace, listeners);
        if (ExhaustsOnlyItself())
            trace = Answers([nameof(AbstractModel.AfterCardExhausted)], trace, listeners);

        if (trace?.Steps.Count > own || vocabulary.Moves.Raised.Count > raised)
            trace = Notes(trace);

        if (trace is not null && GameplayMods.Any && IsEndChanged(trace))
        {
            ForecastLog.Stops(HOW_IT_PLAYS);
            return null;
        }

        return trace;
    }

    /// <summary>
    ///     Whether another mod changes how the game plays the card, whatever the card does.
    /// </summary>
    private bool IsPlayChanged()
    {
        return Changes(typeof(CardModel), nameof(CardModel.OnPlayWrapper))
            || Changes(typeof(Hook), nameof(Hook.BeforeCardPlayed));

        bool Changes(Type type, string name)
        {
            return IsChanged(Lasting(), type, name, Trace.Empty) && IsChanged(tracer, type, name, Trace.Empty);
        }
    }

    /// <summary>
    ///     Whether another mod changes what ends the play, once the card has done what it does in
    ///     <paramref name="done"/>. A mod can go by the keywords of the card, which a power that it gives
    ///     may change.
    /// </summary>
    private bool IsEndChanged(Trace done)
    {
        return IsChanged(
                Lasting(),
                typeof(Hook),
                nameof(Hook.AfterCardPlayed),
                Trace.Empty with { Memory = done.Memory }
            )
            || (CardVocabulary.GivesKeywords(done.Steps)
                && OtherMods.IsPatched(AccessTools.Method(typeof(Hook), nameof(Hook.AfterCardPlayed))));
    }

    /// <summary>
    ///     Returns a reader that goes by nothing the card may have changed in the fight by the time it is
    ///     asked.
    /// </summary>
    private CodeTracer Lasting()
    {
        return new CodeTracer(new AnyMoment(card.Owner.Creature, card, true));
    }

    /// <summary>
    ///     Whether another mod changes a method that the game plays the card with, as far as
    ///     <paramref name="reader"/> can tell once <paramref name="before"/> has been written down.
    /// </summary>
    private bool IsChanged(CodeTracer reader, Type type, string name, Trace before)
    {
        MethodInfo method = AccessTools.Method(type, name);
        return reader.IsChanged(method, ArgumentsFor(method), before);
    }

    /// <summary>
    ///     Returns what the game gives a <paramref name="method"/> that it plays the card with, after the
    ///     card itself when that is what it calls the method on.
    /// </summary>
    private IReadOnlyList<object?> ArgumentsFor(MethodInfo method)
    {
        IEnumerable<object?> given = method.GetParameters().Select(p => p.Name == "isAutoPlay" ? 0 : ArgumentFor(p));
        return method.IsStatic ? [.. given] : [card, .. given];
    }

    private PileType UsualPile()
    {
        return card.IsDupe || card.Type == CardType.Power ? PileType.None :
            exhausts || card.ExhaustOnNextPlay ? PileType.Exhaust : PileType.Discard;
    }

    /// <summary>
    ///     Whether the card exhausts and does so to no other card.
    /// </summary>
    private bool ExhaustsOnlyItself()
    {
        return exhausts
            && !vocabulary.Moves.Raised.Contains(nameof(AbstractModel.AfterCardExhausted))
            && !MovesResult();
    }

    /// <summary>
    ///     Whether anything may send the played card somewhere other than its usual pile.
    /// </summary>
    private bool MovesResult()
    {
        return card.ExhaustOnNextPlay || redirecting.Count > 0;
    }

    /// <summary>
    ///     Whether <paramref name="listener"/> may change where the card goes, or do anything else when the
    ///     game asks it.
    /// </summary>
    private bool Redirects(AbstractModel listener)
    {
        return ModelCode
                .AnswersOf(listener.GetType())
                .TryGetValue(nameof(AbstractModel.ModifyCardPlayResultLocation), out MethodInfo? hook)
            && Answer(listener, hook, Trace.Empty) is not
            {
                Steps.Count: 0, Memory.Count: 0,
            };
    }

    /// <summary>
    ///     Returns what makes something at the end of the turn depend on cards in a way the card leaves
    ///     open, if anything does. This can be what is left in the hand once it has moved other
    ///     cards. It can also be a card that plays itself from another pile, or a power that joins
    ///     with something else to answer what happens there.
    /// </summary>
    private string? HiddenTurnEffect(Trace trace)
    {
        bool movesCards = vocabulary.Moves.MovesCards;
        IEnumerable<CardModel> exhausted = vocabulary.Moves.Raised.Contains(nameof(AbstractModel.AfterCardExhausted))
            ?
            card.Owner.PlayerCombatState!.AllCards
            : ExhaustsOnlyItself()
                ? [card]
                : [];
        return combat.Creatures.Any(c => StartsAChain(c, trace)) ? "what may answer a power or a card it gives" :
            (movesCards || MovesResult() || pile is null) && TurnReaders.ReadsHand(card.Owner, AnswersExhaust) ? "the hand it leaves" :
            exhausted.Any(c => !c.HasTurnEndInHandEffect && UnreadEffects.MayChangeHpOrBlock(c.GetType()))
                ? "a card it may exhaust" :
            movesCards && MayLeaveEtherealCards() ? "an Ethereal card it may leave in the hand" :
            movesCards
            && card.Owner.PlayerCombatState!.AllCards.Any(c => c is IAmInvincible && c.Pile?.Type != PileType.Draw)
                ? "a card that plays itself from the draw pile" :
            MovesResult() && UnreadEffects.MayChangeHpOrBlock(card.GetType()) ? "where the card itself goes" : null;
    }

    /// <summary>
    ///     Whether anything in the fight may act when a card exhausts.
    /// </summary>
    private bool AnswersExhaust()
    {
        return listeners.Any(l => ModelCode.MayAnswer(l, combat, nameof(AbstractModel.AfterCardExhausted)));
    }

    /// <summary>
    ///     Whether <paramref name="creature"/> answers more at a turn boundary with what the card gives
    ///     it.
    /// </summary>
    private bool StartsAChain(Creature creature, Trace trace)
    {
        List<Type> given = trace
            .Steps.OfType<CardPower>()
            .Where(p => p.Target is CardTarget.One one ? one.Id == CreatureMap.TryIdOf(creature) : creature.IsEnemy)
            .Select(p => PowerKeys.ModelOf(p.PowerId).GetType())
            .ToList();
        bool createsCards = creature == card.Owner.Creature
            && vocabulary.Moves.Raised.Contains(nameof(AbstractModel.AfterCardGeneratedForCombat));
        if (given.Count == 0 && !createsCards)
            return false;

        List<Type> held = listeners.Where(l => FightCode.HolderOf(l) == creature).Select(l => l.GetType()).ToList();
        List<Type> cards = creature.Player?.PlayerCombatState?.AllCards.Select(c => c.GetType()).ToList() ?? [];
        return UnreadEffects.Chained(held.Concat(given), () => createsCards || HasSly(), cards).Count
            > UnreadEffects.Chained(held, HasSly, cards).Count;

        bool HasSly()
        {
            return UnreadEffects.HasSly(creature.Player);
        }
    }

    /// <summary>
    ///     Whether a card that comes to the hand may exhaust as the turn ends, and something answers that.
    /// </summary>
    private bool MayLeaveEtherealCards()
    {
        return AnswersExhaust()
            && (vocabulary.Moves.Raised.Contains(nameof(AbstractModel.AfterCardGeneratedForCombat))
                || card.Owner.PlayerCombatState!.AllCards.Any(c => c.Keywords.Contains(CardKeyword.Ethereal)));
    }

    /// <summary>
    ///     Whether the card gives a power that may answer the same card, once it is played.
    /// </summary>
    private bool GivesAnAnswer(Trace trace)
    {
        return trace
            .Steps.OfType<CardPower>()
            .Select(p => PowerKeys.ModelOf(p.PowerId).GetType())
            .Distinct()
            .Any(MayAnswer);

        bool MayAnswer(Type power)
        {
            IReadOnlyDictionary<string, MethodInfo> reactions = ModelCode.ReactionsOf(power);
            return after
                .Concat(vocabulary.Moves.Raised)
                .Where(reactions.ContainsKey)
                .Any(h => Answer(new Stub(power), reactions[h], trace)?.Steps.Count != trace.Steps.Count);
        }
    }

    private Trace? PlayOut(Trace? from)
    {
        return OnPlay(card.Affliction, OnPlay(card.Enchantment, OnPlay(card, from)));
    }

    private Trace? OnPlay(AbstractModel? model, Trace? from)
    {
        if (model is null || from is null)
            return from;

        MethodInfo method = model
            .GetType()
            .GetMethod("OnPlay", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        Trace? trace = ModelCode.Follow(
            tracer,
            method,
            [model, .. method.GetParameters().Select(p => ArgumentFor(p))],
            from
        );
        if (trace is null)
            ForecastLog.Stops("the code for playing", model, tracer.Stopped);

        return trace;
    }

    /// <summary>
    ///     Follows each of <paramref name="told"/> through <paramref name="hooks"/>, which run once, in
    ///     order.
    /// </summary>
    private Trace? Answers(IEnumerable<string> hooks, Trace? from, IReadOnlyList<AbstractModel> told)
    {
        foreach (string hook in hooks)
        {
            foreach (AbstractModel listener in told)
            {
                if (from is null)
                    return null;

                if (!ModelCode.AnswersOf(listener.GetType()).TryGetValue(hook, out MethodInfo? method))
                    continue;

                from = Answer(listener, method, from);
                if (from is null)
                    ForecastLog.Stops($"the {hook} hook", listener, tracer.Stopped);
            }
        }

        return from;
    }

    /// <summary>
    ///     Returns the attack that the card makes, or <see langword="null"/> when it makes another number of
    ///     them, or changes itself around one.
    /// </summary>
    private CardDamage? OnlyAttackOf(Trace? trace)
    {
        return trace?.Steps.OfType<CardDamage>().Where(d => d.IsAttack).Take(2).ToList() is [var only]
            && !attacking.Any(ModelCode.AnswersOf(card.GetType()).ContainsKey)
                ? only
                : null;
    }

    /// <summary>
    ///     Returns <paramref name="from"/> with what answers the end of the card's only attack. The code
    ///     after the attack was followed without that, so this starts the card again from
    ///     <paramref name="started"/> to see that it does the same.
    /// </summary>
    private Trace? AfterAttack(Trace? started, Trace? from)
    {
        Trace? answered = AroundAttack(nameof(AbstractModel.AfterAttack), from);
        if (from is null || answered is null || answered.Steps.Count == from.Steps.Count || from.Steps[^1].Equals(attack))
            return answered;

        vocabulary.AnsweredAttack = attack;
        vocabulary.Played = false;
        bool isSame = PlayOut(started)?.Steps.SequenceEqual(from.Steps) == true;
        vocabulary.Played = true;
        if (isSame)
            return answered;

        ForecastLog.Stops("what the card does after an attack that something answers");
        return null;
    }

    /// <summary>
    ///     Follows each listener through <paramref name="hook"/>, which runs once, right before or after the
    ///     card's only attack. What they do comes there, ahead of what the card goes on to do.
    /// </summary>
    private Trace? AroundAttack(string hook, Trace? from)
    {
        if (attack is null || from is null)
            return from;

        bool isOver = hook == nameof(AbstractModel.AfterAttack);
        int at = from.Steps.IndexOf(attack) + (isOver ? 1 : 0);
        Stub command = new(typeof(AttackCommand));
        Trace until = (from!) with { Steps = from.Steps.GetRange(0, at) };
        Trace? there = until
            .With(command, "<Attacker>k__BackingField", AttackerOf(from))
            .With(command, "<DamageProps>k__BackingField", (int)GameDamageStages.Props(attack.Flags));
        there = Answers([hook], there, listeners);
        if (there is null)
            return null;

        // The card has already worked out its damage by now.
        if (isOver || there.Steps.Count == at)
            return there with { Steps = there.Steps.AddRange(from.Steps.Skip(at)) };

        ForecastLog.Stops("what answers the start of its attack");
        return null;
    }

    /// <summary>
    ///     Follows each listener through the hooks that the card's steps raise. They can run many times
    ///     while the card resolves, so all they may do is write something down. What answers a power is
    ///     left to <see cref="ReactionReader"/>, which does it as the power is given.
    /// </summary>
    private Trace? Notes(Trace? from)
    {
        if (from is null)
            return null;

        HashSet<string> hooks = [.. always];
        // ReactionReader follows what answers the hits of anything else.
        if (OwnHits(from).Any() || from.Steps.Any(s => s is CardMaxHp))
            hooks.UnionWith(attack is null ? [.. damaging, .. attacking] : damaging);

        if (from.Steps.Any(s => s is CardBlock))
            hooks.UnionWith(blocking);

        if (from.Steps.Any(s => s is CardPower))
            hooks.UnionWith(empowering);

        if (MovesResult())
            hooks.Add(nameof(AbstractModel.AfterCardExhausted));

        if (card.Pile is
            {
                Type: PileType.Hand, Cards.Count: 1,
            })
            hooks.Add(nameof(AbstractModel.AfterHandEmptied));

        Creature? attacker = AttackerOf(from);
        from = from.With(
            new Stub(typeof(AttackCommand)),
            "<Attacker>k__BackingField",
            attacker ?? CodeTracer.Unknown
        );
        List<AbstractModel> hitting = listeners.Where(HitsInACard).ToList();
        dealer = hitting.All(l => FightCode.HolderOf(l) == attacker) ? attacker : null;
        struck = hitting.Count == 0 ? HitBy(from) : null;

        // What a listener wrote down can make it act the next time, as an arrow that falls after three
        // hits does, and one that draws a card raises more hooks. So it goes on until the listeners do
        // neither.
        Trace? last;
        int raised;

        do
        {
            last = from;
            raised = vocabulary.Moves.Raised.Count;
            hooks.UnionWith(vocabulary.Moves.Raised);
            from = NotesOnce(from, hooks);
        } while (from is not null
                 && (vocabulary.Moves.Raised.Count > raised || (!RunsOnce(from) && Unsure(from) > Unsure(last))));

        return from;

        static int Unsure(Trace trace)
        {
            return trace.Memory.Count(m => m.Value == CodeTracer.Unknown);
        }

        // The forecast has readers of its own for these.
        static bool HitsInACard(AbstractModel listener)
        {
            return listener is ThornsPower or FlameBarrierPower or ReflectPower or JuggernautPower;
        }
    }

    /// <summary>
    ///     Returns who makes the attacks of the card, which is Osty for some, or <see langword="null"/>
    ///     when more than one creature does.
    /// </summary>
    private Creature? AttackerOf(Trace trace)
    {
        return OwnHits(trace).Select(d => d.Dealer).Distinct().ToList() switch
        {
            [] or [null] => card.Owner.Creature,
            [{ } id] => Find(id),
            _ => null,
        };
    }

    /// <summary>
    ///     Returns the only creature that the card can hit, or any enemy when it can hit more than one of
    ///     them. This is <see langword="null"/> when it can hit somebody else as well, or something may
    ///     pass a hit on or answer a death with another.
    /// </summary>
    private object? HitBy(Trace trace)
    {
        List<CardTarget> targets = OwnHits(trace).Select(d => d.Target).Distinct().ToList();
        object? hit = targets switch
        {
            [] => null,
            [CardTarget.One only] => Find(only.Id),
            _ => targets.All(t => t is not CardTarget.One one || Find(one.Id).IsEnemy)
                ? new AnyCreature(CombatSide.Enemy)
                : null,
        };
        if (hit is null
            || trace.Steps.Any(s => s is CardMaxHp)
            || listeners.Any(l =>
                ModelCode.ReactionsOf(l.GetType()).ContainsKey(nameof(AbstractModel.AfterDeath))
                && vocabulary.Notes?.IsIdleAtDeath(l) != true
            ))
            return null;

        return listeners.All(l => passingOn.All(h => StaysOn(hit, l, h))) ? hit : null;
    }

    /// <summary>
    ///     Returns the damage in <paramref name="trace"/> that somebody deals by playing the card.
    /// </summary>
    private static IEnumerable<CardDamage> OwnHits(Trace trace)
    {
        return trace.Steps.OfType<CardDamage>().Where(d => d.Source is null);
    }

    private Creature Find(CreatureId id)
    {
        return combat.Creatures.First(c => CreatureMap.TryIdOf(c) == id);
    }

    /// <summary>
    ///     Whether <paramref name="listener"/> surely leaves a hit on <paramref name="target"/> there when
    ///     it is asked in <paramref name="hook"/>.
    /// </summary>
    private bool StaysOn(object target, AbstractModel listener, string hook)
    {
        if (!ModelCode.Answers(listener.GetType(), hook))
            return true;

        MethodInfo method = ModelCode.HookOf(listener.GetType(), hook);
        IEnumerable<object?> given = method.GetParameters().Select(p => p.Name == "target" ? target : ArgumentFor(p));
        return ModelCode.Follow(tracer, method, [listener, .. given])?.Result is { } hit && hit.Equals(target);
    }

    /// <summary>
    ///     Whether the card does one thing to one creature, and moves nothing but itself.
    /// </summary>
    private bool RunsOnce(Trace trace)
    {
        return trace.Steps.Count <= 1
            && vocabulary.Moves.Raised.Count == 0
            && trace.Steps.All(s => s is CardStep step and not CardDamage
                {
                    Hits: > 1,
                }
                && step.Target != CardTarget.EveryEnemy
            );
    }

    private Trace? NotesOnce(Trace from, IReadOnlySet<string> hooks)
    {
        foreach (AbstractModel listener in listeners)
        {
            foreach ((string hook, MethodInfo method) in ModelCode.AnswersOf(listener.GetType()))
            {
                if (!hooks.Contains(hook) || (hook == empowering[^1] && ReactionReader.AnswersPowers(listener)))
                    continue;

                // The card has already read its own numbers by now.
                if (Answer(listener, method, from) is not
                        { } noted
                    || noted.Steps.Count > from.Steps.Count
                    || (listener == card && noted.Memory.Count > from.Memory.Count))
                {
                    ForecastLog.Stops($"the {hook} hook", listener, tracer.Stopped);
                    return null;
                }

                from = from.Or(noted);
            }
        }

        return from;
    }

    /// <summary>
    ///     Returns what <paramref name="listener"/> does in <paramref name="hook"/> after
    ///     <paramref name="from"/>, or <see langword="null"/> when that can't be read. A mod's listener may
    ///     only wait for cards from a pile of the mod's own.
    /// </summary>
    private Trace? Answer(object listener, MethodInfo hook, Trace from)
    {
        Trace? any = Answer(listener, hook, from, CodeTracer.Unknown);
        return any is null
            && !vocabulary.Moves.AreByAnotherMod
            && ModelCode.SaysPile(hook)
                ? ModelCode.InEachPile(p => Answer(listener, hook, from, p))
                : any;
    }

    private Trace? Answer(object listener, MethodInfo hook, Trace from, object? pile)
    {
        vocabulary.Answering = listener as AbstractModel;
        Trace? trace = ModelCode.Follow(
            tracer,
            hook,
            [
                listener,
                .. hook
                    .GetParameters()
                    .Select(p => ModelCode.IsPileLeft(p) ? pile : ArgumentFor(p, hook.ReturnType)),
            ],
            from
        );
        vocabulary.Answering = null;
        bool passesOn = trace is not null
            && (hook.ReturnType == typeof(CardLocation) && usual is not null
                ? usual.Equals(trace.Result)
                : ModelCode.PassesOn(hook, trace.Result));
        return passesOn ? trace : null;
    }

    private object? ArgumentFor(ParameterInfo parameter, Type? changing = null)
    {
        Type type = parameter.ParameterType;
        // Until the card is played, the game tells only of the card and its owner. After that, a hook can
        // be about any card that moves.
        bool isCertain = !vocabulary.Played;
        return type == changing ? type == typeof(CardLocation) && usual is not null ? usual : ModelCode.Given :
            type == typeof(GamePlay) ? play :
            type == typeof(Creature) && parameter.Name == "target" && changing is null ? play.Target :
            type == typeof(Creature) && parameter.Name is "dealer" or "breaker" && dealer is not null ? dealer :
            type == typeof(Creature)
            && parameter.Name is "target" or "creature"
            && struck is not null
            && damaging.Contains(parameter.Member.Name) ? struck :
            type == typeof(CardModel) && parameter.Name == "cardSource" ? card :
            type == typeof(CardModel) && parameter.Name == "card" && (isCertain || !vocabulary.Moves.MovesCards) ? card :
            type == typeof(Player) && isCertain ? card.Owner :
            type.IsInstanceOfType(combat) ? combat :
            type == typeof(AttackCommand) || type == typeof(PlayerChoiceContext) ? new Stub(type) : CodeTracer.Unknown;
    }

    /// <summary>
    ///     Whether anything in the fight works out a stage from live state that the card changes.
    /// </summary>
    private bool MissesChanges(Trace trace)
    {
        if (trace.Steps.OfType<CardPower>().Any(s => combat.Creatures.Any(c => c.Powers.Any(p => IsStuck(p, s)))))
            return true;

        List<PowerModel> given = trace.Steps.OfType<CardPower>().Select(p => PowerKeys.ModelOf(p.PowerId)).ToList();
        given.AddRange(given.OfType<ITemporaryPower>().Select(p => p.InternallyAppliedPower).ToList());
        bool answered = trace.Steps.Any(vocabulary.IsAnswered);
        bool damages = answered || trace.Steps.Any(s => s is CardDamage or CardMaxHp);
        bool blocks = answered || trace.Steps.Any(s => s is CardBlock);
        return listeners
            .Concat(given)
            .Any(l => ModelCode.LookupsOf(l, combat) is
                    {
                        Count: > 0,
                    } lookups
                && MayAlter(l, lookups)
            );

        // Apart from above, where the lambda's captures would be made for every listener.
        bool MayAlter(AbstractModel listener, IReadOnlySet<object> lookups)
        {
            return lookups.Any(o => Alters(listener, o));
        }

        // A listener that can't be copied goes on with the amount it has in the live fight.
        static bool IsStuck(PowerModel held, CardPower added)
        {
            return PowerKeys.Of(held) == added.PowerId && !LedgerListeners.CanCopy(held.GetType());
        }

        bool Alters(AbstractModel listener, object lookup)
        {
            return lookup switch
            {
                FieldInfo field => trace.Memory.ContainsKey((listener, field)) && !AnswersTheSame(listener, trace),
                Type power => given.Any(power.IsInstanceOfType),
                "get_CurrentHp" or nameof(Creature.GetHpPercentRemaining) => damages,
                "get_Block" => damages || blocks,
                "get_Powers" or nameof(Creature.HasPower) or nameof(Creature.GetPower)
                    or nameof(Creature.GetPowerInstances) => given.Count > 0,
                _ => false,
            };
        }
    }

    /// <summary>
    ///     Whether the stages of <paramref name="listener"/> answer the same as in the live fight
    ///     with what the card has them write down. This covers the card's own damage and block, and
    ///     all that comes once it has <paramref name="ended"/>. Pen Nib counts your attacks, and
    ///     only the tenth is any different.
    /// </summary>
    private bool AnswersTheSame(AbstractModel listener, Trace ended)
    {
        return ModelCode
            .StagesOf(listener.GetType())
            .All(s => during.All(d => IsSame(s, card, d)) && IsSame(s, CodeTracer.Unknown, ended));

        bool IsSame(MethodInfo stage, object source, Trace notes)
        {
            ParameterInfo[] parameters = stage.GetParameters();
            // A stage that answers through a reference says more than its result.
            if (parameters.Any(p => p.ParameterType.IsByRef))
                return false;

            object?[] values =
            [
                listener, .. parameters.Select(p => p.ParameterType == stage.ReturnType ? ModelCode.Given :
                    p.Name == "cardSource" ? source : CodeTracer.Unknown
                ),
            ];
            object? now = ModelCode.Follow(tracer, stage, values)?.Result;
            object? then = ModelCode.Follow(tracer, stage, values, Trace.Empty with { Memory = notes.Memory })?.Result;
            return now == ModelCode.Given
                ? then == now
                : now is not null and not Stub && now != CodeTracer.Unknown && now.Equals(then);
        }
    }
}
