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
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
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
        nameof(AbstractModel.AfterEnergySpent), nameof(AbstractModel.AfterStarsSpent),
        nameof(AbstractModel.ModifyCardPlayCount), nameof(AbstractModel.AfterModifyingCardPlayCount),
        nameof(AbstractModel.AfterModifyingCardPlayResultLocation), nameof(AbstractModel.BeforeCardPlayed),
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
        nameof(AbstractModel.AfterModifyingEnergyGain), nameof(AbstractModel.AfterStarsGained),
    ];

    private static readonly string[] damaging =
    [
        nameof(AbstractModel.ModifyAttackHitCount), nameof(AbstractModel.BeforeAttack),
        nameof(AbstractModel.AfterAttack), nameof(AbstractModel.AfterModifyingDamageAmount),
        nameof(AbstractModel.AfterModifyingHpLostBeforeOsty), nameof(AbstractModel.AfterModifyingHpLostAfterOsty),
        nameof(AbstractModel.BeforeDamageReceived), nameof(AbstractModel.AfterBlockBroken),
        nameof(AbstractModel.AfterCurrentHpChanged), nameof(AbstractModel.AfterDamageGiven),
        nameof(AbstractModel.AfterDamageReceived), nameof(AbstractModel.AfterDamageReceivedLate),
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

    private readonly CardModel card;
    private readonly ICombatState combat;
    private readonly IReadOnlyList<AbstractModel> listeners;
    private readonly GamePlay play;
    private readonly CodeTracer tracer;
    private readonly CardVocabulary vocabulary;

    /// <summary>
    ///     Who deals all the damage while the card is played, or <see langword="null"/> when that isn't
    ///     sure.
    /// </summary>
    private Creature? dealer;

    private CardPlays(CardModel card, Creature? target, IRunState run, ICombatState combat)
    {
        this.card = card;
        this.combat = combat;
        listeners = run.IterateHookListeners(combat).ToList();
        vocabulary = new CardVocabulary(card);
        tracer = new CodeTracer(vocabulary);
        play = new GamePlay
        {
            Card = card,
            Player = card.Owner,
            Target = target,
            ResultPile = default(PileType),
            Resources = default(ResourceInfo),
            IsAutoPlay = false,
            PlayIndex = 0,
            PlayCount = 1,
        };
    }

    /// <summary>
    ///     Reads <paramref name="card"/> as its owner would play it on <paramref name="target"/>.
    /// </summary>
    public static PlayedCard Read(CardModel card, Creature? target, IRunState run, ICombatState combat)
    {
        bool canFollow = card.GetEnchantedReplayCount() == 0
            && combat.Creatures.Where(c => c.IsAlive).All(c => c.IsHittable);
        Trace? trace = canFollow ? new CardPlays(card, target, run, combat).Follow() : null;
        return new PlayedCard(
            card,
            new CardPlay(
                card.Id.ToString(),
                CreatureMap.IdOf(card.Owner.Creature),
                trace?.Steps.OfType<CardStep>().ToList()
            ),
            trace?.Steps.OfType<OrbModel>().Select(o => Channelled(o, card.Owner)).ToList() ?? []
        );
    }

    private static OrbModel Channelled(OrbModel orb, Player owner)
    {
        OrbModel channelled = orb.ToMutable();
        channelled.Owner = owner;
        return channelled;
    }

    private Trace? Follow()
    {
        // What ends the play runs once the card has changed the fight, so the fight as it is now only
        // tells what begins it.
        CodeTracer lasting = new(new AnyMoment(card.Owner.Creature, card, true));
        if (IsChanged(lasting, typeof(Hook), nameof(Hook.AfterCardPlayed))
            || (IsChanged(lasting, typeof(CardModel), nameof(CardModel.OnPlayWrapper))
                && IsChanged(tracer, typeof(CardModel), nameof(CardModel.OnPlayWrapper))))
            return null;

        vocabulary.Started = true;
        Trace? trace = Answers(before, Trace.Empty);
        trace = OnPlay(card, trace);
        trace = OnPlay(card.Enchantment, trace);
        trace = OnPlay(card.Affliction, trace);
        vocabulary.Played = true;

        // What answers the parts of the card may or may not have happened by the time the card is done.
        trace = Notes(trace);
        int own = trace?.Steps.Count ?? 0;
        int raised = vocabulary.Moves.Raised.Count;
        trace = Answers(after, trace);
        if (ExhaustsOnlyItself())
            trace = Answers([nameof(AbstractModel.AfterCardExhausted)], trace);

        if (trace?.Steps.Count > own || vocabulary.Moves.Raised.Count > raised)
            trace = Notes(trace);

        return trace is null || MissesChanges(trace) || GivesAnAnswer(trace) || HidesATurnEffect(trace) ? null : trace;
    }

    /// <summary>
    ///     Whether another mod changes a method that the game plays the card with, as far as
    ///     <paramref name="reader"/> can tell.
    /// </summary>
    private bool IsChanged(CodeTracer reader, Type type, string name)
    {
        MethodInfo method = AccessTools.Method(type, name);
        IEnumerable<object?> given = method.GetParameters().Select(p => p.Name == "isAutoPlay" ? 0 : ArgumentFor(p));
        return reader.IsChanged(method, method.IsStatic ? [.. given] : [card, .. given], Trace.Empty);
    }

    /// <summary>
    ///     Whether the card exhausts and does so to no other card.
    /// </summary>
    private bool ExhaustsOnlyItself()
    {
        return card.Keywords.Contains(CardKeyword.Exhaust)
            && !vocabulary.Moves.Raised.Contains(nameof(AbstractModel.AfterCardExhausted))
            && !MovesResult();
    }

    /// <summary>
    ///     Whether anything may send the played card somewhere other than its usual pile.
    /// </summary>
    private bool MovesResult()
    {
        return card.ExhaustOnNextPlay
            || listeners.Any(l =>
                ModelCode.ReactionsOf(l.GetType()).ContainsKey(nameof(AbstractModel.ModifyCardPlayResultLocation))
            );
    }

    /// <summary>
    ///     Whether something at the end of the turn depends on cards or orbs in a way the card leaves
    ///     open: what is left in the hand once it has moved other cards, a card that plays itself from
    ///     another pile, which orb is first in an empty queue, or a power that joins with something else
    ///     to answer what happens there.
    /// </summary>
    private bool HidesATurnEffect(Trace trace)
    {
        bool movesCards = vocabulary.Moves.Raised.Contains(nameof(AbstractModel.AfterCardChangedPiles));
        IEnumerable<CardModel> exhausted = vocabulary.Moves.Raised.Contains(nameof(AbstractModel.AfterCardExhausted))
            ?
            card.Owner.PlayerCombatState!.AllCards
            : ExhaustsOnlyItself()
                ? [card]
                : [];
        bool fillsQueue = trace.Steps.Any(s => s is OrbModel) && card.Owner.PlayerCombatState!.OrbQueue.Orbs.Count == 0;
        return combat.Creatures.Any(c => StartsAChain(c, trace))
            || ((movesCards || MovesResult()) && TurnReaders.ReadsHand(card.Owner))
            || exhausted.Any(c => !c.HasTurnEndInHandEffect && UnreadEffects.MayChangeHpOrBlock(c.GetType()))
            || (movesCards && MayLeaveEtherealCards())
            || (movesCards
                && card.Owner.PlayerCombatState!.AllCards.Any(c => c is IAmInvincible && c.Pile?.Type != PileType.Draw))
            || (MovesResult() && UnreadEffects.MayChangeHpOrBlock(card.GetType()))
            || (fillsQueue
                && listeners.Any(l => ModelCode.Answers(
                        l.GetType(),
                        nameof(AbstractModel.ModifyOrbPassiveTriggerCounts)
                    )
                ));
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
        return listeners.Any(l =>
                ModelCode.ReactionsOf(l.GetType()).ContainsKey(nameof(AbstractModel.AfterCardExhausted))
            )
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

    private Trace? OnPlay(AbstractModel? model, Trace? from)
    {
        if (model is null || from is null)
            return from;

        MethodInfo method = model
            .GetType()
            .GetMethod("OnPlay", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        return ModelCode.Follow(tracer, method, [model, .. method.GetParameters().Select(p => ArgumentFor(p))], from);
    }

    /// <summary>
    ///     Follows each listener through <paramref name="hooks"/>, which run once, in order.
    /// </summary>
    private Trace? Answers(IEnumerable<string> hooks, Trace? from)
    {
        foreach (string hook in hooks)
        {
            foreach (AbstractModel listener in listeners)
            {
                if (from is null)
                    return null;

                if (ModelCode.ReactionsOf(listener.GetType()).TryGetValue(hook, out MethodInfo? method))
                    from = Answer(listener, method, from);
            }
        }

        return from;
    }

    /// <summary>
    ///     Follows each listener through the hooks that the card's steps raise. They can run many times
    ///     while the card resolves, so all they may do is write something down.
    /// </summary>
    private Trace? Notes(Trace? from)
    {
        if (from is null)
            return null;

        HashSet<string> hooks = [.. always];
        if (from.Steps.Any(s => s is CardDamage or CardMaxHp))
            hooks.UnionWith(damaging);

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

        // Osty makes the attack of some cards.
        Creature you = card.Owner.Creature;
        bool isYours = from.Steps.OfType<CardDamage>().All(d => d.Dealer is null);
        from = from.With(
            new Stub(typeof(AttackCommand)),
            "<Attacker>k__BackingField",
            isYours ? you : CodeTracer.Unknown
        );
        dealer = isYours && !listeners.Any(l => HitsInACard(l) && FightCode.HolderOf(l) != you) ? you : null;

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
            foreach ((string hook, MethodInfo method) in ModelCode.ReactionsOf(listener.GetType()))
            {
                if (!hooks.Contains(hook))
                    continue;

                // The card has already read its own numbers by now.
                if (Answer(listener, method, from) is not
                        { } noted
                    || noted.Steps.Count > from.Steps.Count
                    || (listener == card && noted.Memory.Count > from.Memory.Count))
                    return null;

                from = from.Or(noted);
            }
        }

        return from;
    }

    private Trace? Answer(object listener, MethodInfo hook, Trace from)
    {
        Trace? trace = ModelCode.Follow(
            tracer,
            hook,
            [listener, .. hook.GetParameters().Select(p => ArgumentFor(p, hook.ReturnType))],
            from
        );
        return trace is not null && ModelCode.PassesOn(hook, trace.Result) ? trace : null;
    }

    private object? ArgumentFor(ParameterInfo parameter, Type? changing = null)
    {
        Type type = parameter.ParameterType;
        return type == changing ? ModelCode.Given :
            type == typeof(GamePlay) ? play :
            type == typeof(Creature) && parameter.Name == "target" && changing is null ? play.Target :
            type == typeof(Creature) && parameter.Name == "dealer" && dealer is not null ? dealer :
            type == typeof(CardModel) && parameter.Name == "cardSource" ? card :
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
        bool damages = trace.Steps.Any(s => s is CardDamage or CardMaxHp);
        bool blocks = trace.Steps.Any(s => s is CardBlock);
        return listeners.Concat(given).Any(l => ModelCode.LookupsOf(l, combat).Any(o => Alters(l, o)));

        // A listener that can't be copied goes on with the amount it has in the live fight.
        static bool IsStuck(PowerModel held, CardPower added)
        {
            return PowerKeys.Of(held) == added.PowerId && !LedgerListeners.CanCopy(held.GetType());
        }

        bool Alters(AbstractModel listener, object lookup)
        {
            return lookup switch
            {
                FieldInfo field => trace.Memory.ContainsKey((listener, field)),
                Type power => given.Any(power.IsInstanceOfType),
                "get_CurrentHp" or nameof(Creature.GetHpPercentRemaining) => damages,
                "get_Block" => damages || blocks,
                "get_Powers" or nameof(Creature.HasPower) or nameof(Creature.GetPower)
                    or nameof(Creature.GetPowerInstances) => given.Count > 0,
                _ => false,
            };
        }
    }
}
