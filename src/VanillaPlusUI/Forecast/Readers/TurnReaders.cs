using System;
using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Builds the readers for the game's own turn effects over one live combat. The rules are in
///     <see cref="PowerRules"/>, <see cref="OwnedRules"/>, and the readers beside them; this reads
///     each number they need from the power, relic, orb, or card that declares it.
/// </summary>
internal sealed class TurnReaders
{
    private static readonly AccessTools.FieldRef<GlassOrb, decimal> glassDamage
        = AccessTools.FieldRefAccess<GlassOrb, decimal>("_passiveVal");

    /// <summary>
    ///     The game's own types with an effect at a turn boundary that these readers forecast, or that
    ///     acts only on the first turn of a fight, before any forecast starts.
    /// </summary>
    private static readonly HashSet<Type> read =
    [
        // Powers.
        typeof(PlatingPower), typeof(RegenPower), typeof(PoisonPower), typeof(DoomPower), typeof(HailstormPower),
        typeof(TheBombPower), typeof(ConstrictPower), typeof(DemisePower), typeof(DisintegrationPower),
        typeof(InsatiableDominionPower), typeof(MagicBombPower), typeof(BlockNextTurnPower),
        typeof(SelfFormingClayPower), typeof(ToricToughnessPower), typeof(CoolantPower), typeof(CrimsonMantlePower),
        typeof(InfernoPower), typeof(GodByrdPower), typeof(RollingBoulderPower), typeof(LoopPower),
        typeof(RampartPower), typeof(BeaconOfHopePower), typeof(JuggernautPower), typeof(NecroMasteryPower),
        typeof(ThornsPower), typeof(FlameBarrierPower), typeof(ReflectPower), typeof(TheGambitPower),
        // Relics.
        typeof(Orichalcum), typeof(FakeOrichalcum), typeof(CloakClasp), typeof(RippleBasin), typeof(ScreamingFlagon),
        typeof(StoneCalendar), typeof(ObsidianVice), typeof(ParryingShield), typeof(HornCleat), typeof(CaptainsWheel),
        typeof(MercuryHourglass), typeof(MrStruggles), typeof(Sai),
        // Orbs.
        typeof(LightningOrb), typeof(FrostOrb), typeof(GlassOrb),
        // The first turn only.
        typeof(BathTowel), typeof(BloodVial), typeof(FakeBloodVial), typeof(DiamondDiadem), typeof(FestivePopper),
        typeof(RoyalPoison), typeof(WhisperingEarring),
    ];

    private readonly ICombatState combat;
    private readonly TurnEffects effects;
    private readonly CreatureMap map;
    private readonly OwnedRules owned;
    private readonly PowerRules powers;
    private readonly ITurnStages stages;

    /// <summary>
    ///     The readers that act at a set step, in the order they act within one.
    /// </summary>
    public IReadOnlyList<IEffectReader> Effects { get; }

    /// <summary>
    ///     The readers that answer another change.
    /// </summary>
    public IReadOnlyList<IReactiveReader> Reactions { get; }

    public TurnReaders(ICombatState combat, CreatureMap map, ITurnStages stages)
    {
        this.combat = combat;
        this.map = map;
        this.stages = stages;
        effects = new TurnEffects(stages);
        powers = new PowerRules(effects);
        owned = new OwnedRules(effects);
        Effects = [new TurnReader(Powers(), Owned()), Orbs(), Hands()];
        Reactions = AllReactions();
    }

    /// <summary>
    ///     Whether these readers forecast everything <paramref name="listener"/> does at a turn boundary.
    /// </summary>
    public static bool Reads(AbstractModel listener)
    {
        return read.Contains(listener.GetType());
    }

    /// <summary>
    ///     Whether Pael's Eye exhausts the player's hand and gives them another turn, as it does once a
    ///     fight when they end a turn without playing a card.
    /// </summary>
    private static bool LosesHand(Player player)
    {
        return player.Relics.OfType<PaelsEye>().Any(r => r.ShouldTakeExtraTurnEarly(player));
    }

    private static int HandCount(Player player)
    {
        return LosesHand(player) ? 0 : PileType.Hand.GetPile(player).Cards.Count;
    }

    private static decimal SelfDamage(PowerModel? power)
    {
        return power?.DynamicVars["SelfDamage"].BaseValue ?? 0m;
    }

    private IEnumerable<PowerEffect> Powers()
    {
        string plating = PowerKeys.Of<PlatingPower>();
        return
        [
            PowerRules.Asleep(PowerKeys.Of<AsleepPower>(), plating), .. powers.Plating(plating, PlatingDrop),
            powers.Regen(PowerKeys.Of<RegenPower>()),
            powers.Hailstorm(PowerKeys.Of<HailstormPower>(), HasFrostForHailstorm),
            powers.HurtsAfterTurn(PowerKeys.Of<ConstrictPower>(), TurnPoint.AfterEnd),
            powers.HurtsAfterTurn(
                PowerKeys.Of<DemisePower>(),
                TurnPoint.AfterEnd,
                DamageFlags.Unblockable | DamageFlags.Unpowered
            ),
            powers.HurtsAfterTurn(PowerKeys.Of<DisintegrationPower>(), TurnPoint.AfterEndLate),
            PowerRules.EndsWithTurn(PowerKeys.Of<ShadowmeldPower>()),
            powers.BlockNextTurn(PowerKeys.Of<BlockNextTurnPower>()),
            powers.BlockNextTurn(PowerKeys.Of<SelfFormingClayPower>()),
            powers.Coolant(PowerKeys.Of<CoolantPower>(), id => OrbsOf(id).Select(o => o.Id).Distinct().Count()),
            powers.CrimsonMantle(
                PowerKeys.Of<CrimsonMantlePower>(),
                id => SelfDamage(map[id].GetPower<CrimsonMantlePower>())
            ),
            powers.Inferno(PowerKeys.Of<InfernoPower>(), id => SelfDamage(map[id].GetPower<InfernoPower>())),
            powers.HitsAllNextTurn(PowerKeys.Of<GodByrdPower>()),
        ];
    }

    /// <summary>
    ///     How much Plating <paramref name="owner"/> loses as its next turn starts. An enemy loses none in
    ///     the first round.
    /// </summary>
    private int PlatingDrop(CreatureId owner)
    {
        if (map[owner].Side == CombatSide.Player)
            return 1;

        return combat.RoundNumber == 1
            ? 0
            : map[owner].GetPower<PlatingPower>()?.DynamicVars["Decrement"].IntValue ?? combat.Players.Count;
    }

    private bool HasFrostForHailstorm(CreatureId owner)
    {
        // A card preview can forecast a Hailstorm the player doesn't have yet, which declares the same number.
        HailstormPower hailstorm = map[owner].GetPower<HailstormPower>() ?? ModelDb.Power<HailstormPower>();
        return OrbsOf(owner).Count(o => o is FrostOrb) >= hailstorm.DynamicVars["FrostOrbs"].IntValue;
    }

    private IReadOnlyList<OrbModel> OrbsOf(CreatureId owner)
    {
        return map[owner].Player?.PlayerCombatState?.OrbQueue.Orbs ?? [];
    }

    private IEnumerable<OwnedEffect> Owned()
    {
        IEnumerable<OwnedEffect> fromPowers = combat.Creatures.SelectMany(c => c.Powers).SelectMany(OfPower);
        IEnumerable<OwnedEffect> fromRelics = combat.Players.SelectMany(p => p.Relics).SelectMany(OfRelic);
        IEnumerable<OwnedEffect> deathBlows = combat
            .Enemies.Where(IntentReader.Has<DeathBlowIntent>)
            .Select(e => owned.DeathBlow(CreatureMap.IdOf(e), e.ModelId.ToString()));
        return fromPowers.Concat(fromRelics).Concat(deathBlows);
    }

    /// <summary>
    ///     Returns the effects of a power that a creature can hold several copies of, or that declares its
    ///     own amount.
    /// </summary>
    private IEnumerable<OwnedEffect> OfPower(PowerModel power)
    {
        CreatureId owner = CreatureMap.IdOf(power.Owner);
        string source = PowerKeys.Of(power);
        return power switch
        {
            TheBombPower
            {
                Amount: <= 1,
            } bomb => [owned.HitAll(RoundStep.PlayerTurnEnd, owner, bomb.DynamicVars.Damage.BaseValue, source)],
            MagicBombPower
                {
                    Applier:
                    { } applier,
                } bomb =>
                [
                    owned.HurtsAfterTurn(
                        RoundStep.PlayerAfterTurnEnd,
                        owner,
                        CreatureMap.TryIdOf(applier),
                        bomb.Amount,
                        source
                    ),
                ],
            InsatiableDominionPower dominion =>
            [
                owned.HurtsAfterTurn(
                    RoundStep.PlayerAfterTurnEndLate,
                    owner,
                    null,
                    dominion.DynamicVars.Damage.BaseValue,
                    source
                ),
            ],
            SandpitPower
                {
                    Target:
                    { } target,
                } sandpit =>
                [
                    owned.Sandpit(
                        owner,
                        sandpit.Amount,
                        [
                            CreatureMap.IdOf(target),
                            .. target.Pets.Where(p => p.IsAlive && p.Monster is Osty).Select(CreatureMap.IdOf),
                        ],
                        source
                    ),
                ],
            ToricToughnessPower toric =>
            [
                owned.Block(RoundStep.PlayerBlockClear, owner, toric.DynamicVars.Block.BaseValue, source),
            ],
            RollingBoulderPower boulder => [owned.HitAll(RoundStep.PlayerSetUp, owner, boulder.Amount, source)],
            RampartPower rampart =>
            [
                owned.Rampart(
                    owner,
                    rampart.Amount,
                    combat.Enemies.Where(e => e.Monster is TurretOperator).Select(CreatureMap.IdOf).ToList(),
                    source
                ),
            ],
            _ => [],
        };
    }

    private IEnumerable<OwnedEffect> OfRelic(RelicModel relic)
    {
        Player player = relic.Owner;
        if (player.PlayerCombatState is not
            { } state)
            return [];

        CreatureId owner = CreatureMap.IdOf(player.Creature);
        string source = relic.Id.ToString();
        int turn = state.TurnNumber;
        int hand = HandCount(player);
        DynamicVarSet vars = relic.DynamicVars;
        return relic switch
        {
            Orichalcum or FakeOrichalcum => [owned.Orichalcum(owner, vars.Block.BaseValue, source)],
            CloakClasp when hand > 0 =>
            [
                owned.Block(RoundStep.PlayerTurnEnd, owner, (int)(hand * vars.Block.BaseValue), source),
            ],
            RippleBasin when !AttackedThisTurn(player) =>
            [
                owned.Block(RoundStep.PlayerTurnEnd, owner, vars.Block.BaseValue, source),
            ],
            ScreamingFlagon when hand == 0 =>
            [
                owned.HitAll(RoundStep.PlayerTurnEnd, owner, vars.Damage.BaseValue, source),
            ],
            StoneCalendar when turn == vars["DamageTurn"].IntValue =>
            [
                owned.HitAll(RoundStep.PlayerTurnEnd, owner, vars.Damage.BaseValue, source),
            ],
            ObsidianVice when hand > 0 =>
            [
                owned.HitRandom(RoundStep.PlayerTurnEnd, owner, vars.Damage.BaseValue * hand, source),
            ],
            ParryingShield => [owned.ParryingShield(owner, vars.Block.BaseValue, vars.Damage.BaseValue, source)],
            // These two give block as the second and the third turn start, and declare no number for the turn.
            HornCleat when turn == 1 => [owned.Block(RoundStep.PlayerBlockClear, owner, vars.Block.BaseValue, source)],
            CaptainsWheel when turn == 2 =>
            [
                owned.Block(RoundStep.PlayerBlockClear, owner, vars.Block.BaseValue, source),
            ],
            MercuryHourglass => [owned.HitAll(RoundStep.PlayerSetUp, owner, vars.Damage.BaseValue, source)],
            MrStruggles => [owned.HitAll(RoundStep.PlayerSetUp, owner, turn + 1, source)],
            Sai => [owned.Block(RoundStep.PlayerTurnStart, owner, vars.Block.BaseValue, source)],
            _ => [],
        };
    }

    private bool AttackedThisTurn(Player player)
    {
        return CombatManager.Instance.History.CardPlaysFinished.Any(e =>
            e.HappenedThisTurn(combat) && e.CardPlay.Card.Type == CardType.Attack && e.CardPlay.Player == player
        );
    }

    private OrbReader Orbs()
    {
        Dictionary<CreatureId, IReadOnlyList<Orb>> orbs = combat.Players.ToDictionary(
            p => CreatureMap.IdOf(p.Creature),
            p => (IReadOnlyList<Orb>)OrbsOf(CreatureMap.IdOf(p.Creature)).Select(ToOrb).ToList()
        );
        return new OrbReader(orbs, PowerKeys.Of<HibernatePower>(), PowerKeys.Of<LoopPower>(), effects);
    }

    private Orb ToOrb(OrbModel orb)
    {
        OrbPassive passive = orb switch
        {
            _ when !LedgerListeners.IsFromGame(orb) => OrbPassive.None,
            LightningOrb => OrbPassive.HitRandom,
            FrostOrb => OrbPassive.Block,
            GlassOrb => OrbPassive.HitAll,
            _ => OrbPassive.None,
        };
        int triggers = combat
            .IterateHookListeners()
            .Where(LedgerListeners.IsFromGame)
            .Aggregate(1, (count, listener) => listener.ModifyOrbPassiveTriggerCounts(orb, count));
        string focus = PowerKeys.Of<FocusPower>();
        CreatureId owner = CreatureMap.IdOf(orb.Owner.Creature);
        decimal withoutFocus = orb.PassiveVal - orb.Owner.Creature.GetPowerAmount<FocusPower>();
        return new Orb(orb.Id.ToString(), passive, triggers, Amount);

        decimal Amount(Ledger ledger, int past)
        {
            // Each trigger takes one from Glass, never below zero, and Focus comes on top.
            decimal spent = orb is GlassOrb glass ? Math.Min(past, glassDamage(glass)) : 0m;
            return (withoutFocus - spent) + ledger[owner].PowerAmount(focus);
        }
    }

    private HandReader Hands()
    {
        return new HandReader(
            combat.Players.ToDictionary(p => CreatureMap.IdOf(p.Creature), ToHand),
            OnExhaust,
            effects
        );
    }

    private Hand ToHand(Player player)
    {
        IReadOnlyList<CardModel> cards = PileType.Hand.GetPile(player).Cards;
        if (LosesHand(player))
            return new Hand(cards.Count, []);

        return new Hand(
            cards.Count(c => !c.HasTurnEndInHandEffect && IsEthereal(c)),
            cards.Where(c => c.HasTurnEndInHandEffect).Select(c => ToHandCard(c, cards.Count)).ToList()
        );
    }

    private bool IsEthereal(CardModel card)
    {
        return card.Keywords.Contains(CardKeyword.Ethereal)
            && combat.IterateHookListeners().Where(LedgerListeners.IsFromGame).All(l => l.ShouldEtherealTrigger(card));
    }

    /// <summary>
    ///     Reads what a card does to its owner. The game's cards declare the damage as a number of their
    ///     own, apart from Regret, which counts the hand. The ones that declare neither, such as Doubt,
    ///     change no HP.
    /// </summary>
    private static HandCard ToHandCard(CardModel card, int handCount)
    {
        const DamageFlags hpLoss = DamageFlags.Unblockable | DamageFlags.Unpowered | DamageFlags.Move;
        bool exhausts = card.Keywords.Contains(CardKeyword.Ethereal);
        string source = card.Id.ToString();

        if (!LedgerListeners.IsFromGame(card))
            return new HandCard(source, 0m, DamageFlags.None, exhausts);

        if (card is Regret)
            return new HandCard(source, handCount, hpLoss, exhausts);

        if (card.DynamicVars.Values.OfType<DamageVar>().FirstOrDefault() is
            { } damage)
            return new HandCard(source, damage.BaseValue, Flags(damage.Props), exhausts);

        decimal lost = card.DynamicVars.Values.OfType<HpLossVar>().FirstOrDefault()?.BaseValue ?? 0m;
        return new HandCard(source, lost, hpLoss, exhausts);
    }

    private static DamageFlags Flags(ValueProp props)
    {
        DamageFlags flags = DamageFlags.None;
        if (props.HasFlag(ValueProp.Unblockable))
            flags |= DamageFlags.Unblockable;

        if (props.HasFlag(ValueProp.Unpowered))
            flags |= DamageFlags.Unpowered;

        if (props.HasFlag(ValueProp.Move))
            flags |= DamageFlags.Move;

        return flags;
    }

    /// <summary>
    ///     Returns what Feel No Pain, Charon's Ashes, and Forgotten Soul do when a card of
    ///     <paramref name="owner"/> exhausts.
    /// </summary>
    private IReadOnlyList<ForecastEffect> OnExhaust(CreatureId owner, Ledger ledger)
    {
        List<ForecastEffect> answers = [];
        if (ledger[owner].PowerAmount(PowerKeys.Of<FeelNoPainPower>()) is var block and > 0)
            answers.Add(effects.Block(owner, block, PowerKeys.Of<FeelNoPainPower>()));

        foreach (RelicModel relic in map[owner].Player!.Relics)
        {
            if (relic is CharonsAshes)
                answers.Add(effects.HitAll(owner, relic.DynamicVars.Damage.BaseValue, relic.Id.ToString()));
            else if (relic is ForgottenSoul)
                answers.Add(effects.HitRandom(owner, relic.DynamicVars.Damage.BaseValue, relic.Id.ToString()));
        }

        return answers;
    }

    private IReadOnlyList<IReactiveReader> AllReactions()
    {
        return
        [
            new SleepReader(PowerKeys.Of<AsleepPower>(), PowerKeys.Of<PlatingPower>(), true),
            new SleepReader(PowerKeys.Of<SlumberPower>(), PowerKeys.Of<PlatingPower>(), false),
            new BeaconReader(PowerKeys.Of<BeaconOfHopePower>(), stages, effects),
            new JuggernautReader(PowerKeys.Of<JuggernautPower>(), effects),
            new InfernoReader(PowerKeys.Of<InfernoPower>(), effects),
            new NecroMasteryReader(PowerKeys.Of<NecroMasteryPower>(), id => map[id].Monster is Osty, effects),
            new RetaliationReader(
                PowerKeys.Of<ThornsPower>(),
                PowerKeys.Of<FlameBarrierPower>(),
                PowerKeys.Of<ReflectPower>(),
                effects
            ),
            new GambitReader(PowerKeys.Of<TheGambitPower>()),
        ];
    }
}
