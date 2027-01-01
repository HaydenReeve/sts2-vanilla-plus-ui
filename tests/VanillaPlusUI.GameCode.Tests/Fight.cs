using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Encounters.Mocks;
using MegaCrit.Sts2.Core.Models.Monsters.Mocks;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     A fight in the game's own code. Set it up, then <see cref="Play"/> forecasts the round, plays
///     it for real, and says where the two differ.
/// </summary>
internal sealed class Fight : IDisposable
{
    private const string DEAD = "dead";

    private readonly CombatState combat;
    private readonly Later later = new();
    private readonly IReadOnlyList<Player> players;

    public Creature You => players[0].Creature;

    public Player Me => players[0];

    /// <summary>The other players.</summary>
    public IEnumerable<Creature> Others => players.Skip(1).Select(p => p.Creature);

    public IReadOnlyList<Creature> Enemies => combat.Enemies;

    /// <summary>
    ///     Whether the fight is won or lost, or a card has ended your turn.
    /// </summary>
    public bool IsOver => CombatManager.Instance.IsOverOrEnding || CombatManager.Instance.IsPlayerReadyToEndTurn(Me);

    /// <summary>
    ///     How many turns the players have started, together.
    /// </summary>
    private int TurnsStarted => players.Sum(p => p.PlayerCombatState!.TurnNumber);

    /// <summary>
    ///     Starts a fight against enemies that each attack once a turn for <paramref name="damage"/>, on
    ///     the players' first turn, with 80 HP a player, 40 HP an enemy, and 10 energy. The players have
    ///     no cards or relics, or those <paramref name="character"/> starts a run with, and
    ///     <paramref name="rule"/> is a modifier of the run.
    /// </summary>
    public Fight(int enemies = 1, int damage = 10, int playerCount = 1, Type? character = null, Type? rule = null) :
        this(
            typeof(MockMonsterEncounter),
            playerCount,
            character,
            combat =>
            {
                for (int i = 0; i < enemies; i++)
                {
                    MockAttackMonster monster = (MockAttackMonster)ModelDb.Monster<MockAttackMonster>().ToMutable();
                    monster.DamageToDeal = damage;
                    combat.AddCreature(combat.CreateCreature(monster, CombatSide.Enemy, null));
                }
            },
            rule
        )
    {
        foreach (Creature enemy in Enemies)
            SetHp(enemy, 40, 40);
    }

    /// <summary>
    ///     Starts one of the game's own encounters, on the same terms for the players.
    /// </summary>
    public Fight(Type encounter, int playerCount = 1, Type? character = null) : this(
        encounter,
        playerCount,
        character,
        combat =>
        {
            combat.Encounter!.GenerateMonstersWithSlots(combat.RunState);
            foreach ((MonsterModel monster, string? slot) in combat.Encounter.MonstersWithSlots)
                combat.AddCreature(combat.CreateCreature(monster, CombatSide.Enemy, slot));
        }
    ) { }

    private Fight(Type encounter, int playerCount, Type? character, Action<CombatState> addEnemies, Type? rule = null)
    {
        Headless.Start();
        SynchronizationContext.SetSynchronizationContext(later);
        players = Enumerable
            .Range(1, playerCount)
            .Select(id => Player.CreateForNewRun(
                    ModelDb.GetById<CharacterModel>(ModelDb.GetId(character ?? typeof(Deprived))),
                    UnlockState.all,
                    (ulong)id
                )
            )
            .ToList();
        List<ModifierModel> rules = rule is null
            ? []
            : [ModelDb.GetById<ModifierModel>(ModelDb.GetId(rule)).ToMutable()];
        RunState run = RunState.CreateForTest(players, modifiers: rules, seed: "FORECAST");
        RunManager.Instance.SetUpTest(run, playerCount == 1 ? new NetSingleplayerGameService() : new Host());
        RunManager.Instance.Launch();

        combat = new CombatState(ModelDb.GetById<EncounterModel>(ModelDb.GetId(encounter)).ToMutable(), run, rules);

        foreach (Player player in players)
        {
            player.MaxEnergy = 10;
            combat.AddPlayer(player);
        }

        addEnemies(combat);
        CombatManager.Instance.SetUpCombat(combat);
        CombatManager.Instance.AfterCombatRoomLoaded();
        foreach (Player player in players)
            SetHp(player.Creature, 80, 80);

        WaitForTurn(0);
    }

    public void Dispose()
    {
        RunManager.Instance.CleanUp();
        // What the game still had to do must not reach the next fight.
        later.Run();
        SynchronizationContext.SetSynchronizationContext(null);
    }

    public static void SetHp(Creature creature, int hp, int maxHp)
    {
        creature.SetMaxHpInternal(maxHp);
        creature.SetCurrentHpInternal(hp);
    }

    public Fight Give(Creature creature, Type power, int amount)
    {
        PowerModel given = ModelDb.GetById<PowerModel>(ModelDb.GetId(power)).ToMutable();
        Creature applier = creature.IsPlayer ? Enemies[0] : You;
        Run(c => PowerCmd.Apply(c, given, creature, amount, applier, null, true));
        return this;
    }

    public Fight Give<T>(Creature creature, int amount) where T : PowerModel
    {
        return Give(creature, typeof(T), amount);
    }

    public Fight GiveRelic(Type relic, Creature? to = null)
    {
        Player owner = to?.Player ?? Me;
        owner.AddRelicInternal(ModelDb.GetById<RelicModel>(ModelDb.GetId(relic)).ToMutable(), silent: true);
        return this;
    }

    public Fight GivePotion(Type potion, Creature? to = null)
    {
        Player owner = to?.Player ?? Me;
        owner.AddPotionInternal(ModelDb.GetById<PotionModel>(ModelDb.GetId(potion)).ToMutable());
        return this;
    }

    /// <summary>
    ///     Puts a new card in one of your piles, or in one of <paramref name="to"/>.
    /// </summary>
    public CardModel Add(PileType pile, Type card, Creature? to = null)
    {
        Player owner = to?.Player ?? Me;
        CardModel added = combat.CreateCard(ModelDb.GetById<CardModel>(ModelDb.GetId(card)), owner);
        pile.GetPile(owner).AddInternal(added);
        return added;
    }

    /// <summary>
    ///     Gives you a pile of <paramref name="type"/> beside the game's own, as a mod does.
    /// </summary>
    public CardPile AddPile(PileType type)
    {
        CardPile added = new(type);
        AccessTools
            .Field(typeof(PlayerCombatState), "_piles")
            .SetValue(Me.PlayerCombatState, Me.PlayerCombatState!.AllPiles.Append(added).ToArray());
        return added;
    }

    /// <summary>
    ///     Gives you <paramref name="slots"/> orb slots and puts an orb in the first empty one.
    /// </summary>
    public Fight AddOrb(Type orb, int slots, Player? to = null)
    {
        Player owner = to ?? Me;
        OrbQueue queue = owner.PlayerCombatState!.OrbQueue;
        queue.AddCapacity(slots - queue.Capacity);
        Run(c => OrbCmd.Channel(c, ModelDb.GetById<OrbModel>(ModelDb.GetId(orb)).ToMutable(), owner));
        return this;
    }

    /// <summary>
    ///     Makes <paramref name="enemy"/> attack for <paramref name="damage"/> several times this turn.
    /// </summary>
    public Fight Attack(Creature enemy, int damage, int hits)
    {
        enemy.Monster!.SetMoveImmediate(
            new MoveState(
                "ATTACKS",
                _ => DamageCmd.Attack(damage).WithHitCount(hits).FromMonster(enemy.Monster).Execute(null),
                new MultiAttackIntent(damage, hits)
            ) { FollowUpStateId = enemy.Monster.NextMove.Id },
            true
        );
        return this;
    }

    public Fight SummonOsty(int hp)
    {
        Run(c => OstyCmd.Summon(c, Me, hp, null));
        return this;
    }

    /// <summary>
    ///     Gives you, or the player whose character is <paramref name="to"/>, a pet that only stands there.
    /// </summary>
    public Creature AddPet<T>(int hp, Creature? to = null) where T : MonsterModel
    {
        Player owner = to?.Player ?? Me;
        Run(_ => PlayerCmd.AddPet<T>(owner));
        Creature pet = owner.PlayerCombatState!.Pets[^1];
        SetHp(pet, hp, hp);
        return pet;
    }

    /// <summary>
    ///     Plays a card for real, without a forecast.
    /// </summary>
    public void PlayNow(CardModel card, Creature? target)
    {
        if (!card.TryManualPlay(target))
            throw new InvalidOperationException($"{card.Id} can't be played.");

        later.Run();
        if (HasStopped())
            Stop();
    }

    /// <summary>
    ///     Ends the turn for real, without a forecast, and waits for the players' next one.
    /// </summary>
    public Fight EndTurn()
    {
        int before = TurnsStarted;
        foreach (Player player in players)
            CombatManager.Instance.SetReadyToEndTurn(player, false);

        foreach (Player player in players.Skip(1))
            CombatManager.Instance.SetReadyToBeginEnemyTurn(player);

        WaitForTurn(before);
        return this;
    }

    /// <summary>
    ///     Compares a round with <paramref name="card"/> as <see cref="Play"/> does, on the first enemy or
    ///     the first other player if it needs a target. It returns <see langword="null"/> when the card
    ///     can't be played.
    /// </summary>
    public Comparison? TryPlay(CardModel card)
    {
        Creature? target = TargetFor(card);
        return card.CanPlayTargeting(target) ? Play(card, target) : null;
    }

    /// <summary>
    ///     Returns the first creature that <paramref name="card"/> can be aimed at, if it needs one.
    /// </summary>
    public Creature? TargetFor(CardModel card)
    {
        return card.TargetType switch
        {
            TargetType.AnyEnemy => Enemies.FirstOrDefault(),
            TargetType.AnyAlly => Others.FirstOrDefault(),
            _ => null,
        };
    }

    /// <summary>
    ///     Forecasts the round, with <paramref name="card"/> played on <paramref name="target"/> when
    ///     there is one, then plays the same round for real and compares every creature after the card and
    ///     where the forecast ends.
    /// </summary>
    public Comparison Play(CardModel? card = null, Creature? target = null)
    {
        // The game works out the card's numbers to draw it, and remembers some of what it finds.
        card?.UpdateDynamicVarPreview(CardPreviewMode.Normal, target, card.DynamicVars);
        byte[] before = SyncedState();
        int faults = ForecastLog.Faults;
        AfterCard spy = new();
        ForecastRun run = Start(card, target, spy);
        run.Advance(TimeSpan.MaxValue);
        if (ForecastLog.Faults > faults)
            return new Comparison(null, ["a part of the forecast failed"]);

        if (!before.AsSpan().SequenceEqual(SyncedState()))
            return new Comparison(null, ["the forecast changed the fight"]);

        if (run.Result is not
            { } result)
            return new Comparison(run.NotPreviewed ?? $"{run.Refused}", []);

        List<string> differences = [];
        List<string> unread = result.Creatures.Values.SelectMany(c => c.NotPreviewed).Distinct().ToList();
        IReadOnlySet<CreatureId> marked = result
            .Creatures.Where(c => c.Value.NotPreviewed.Count > 0)
            .Select(c => c.Key)
            .ToHashSet();
        IReadOnlyList<Creature> creatures = combat.Creatures.ToList();
        // A player who dies comes back with 1 HP once the others win.
        HashSet<Creature> died = creatures.Where(c => c.IsPlayer && c.IsDead).ToHashSet();
        foreach (Player player in players)
            player.Creature.Died += c => died.Add(c);

        List<Ledger> ends = result.Outcomes.Select(o => o.Ledger).ToList();
        ForecastEnd? end = null;

        if (card is not null)
        {
            PlayNow(card, target);
            // The forecast asks nobody anything more once every enemy is dead.
            Compare("after the card", [.. spy.Seen, .. ends.Where(l => !l.Alive(Side.Enemy).Any())], true);
        }

        // Whoever has no mark still has to be right when others have one.
        if (creatures.All(c => marked.Contains(CreatureMap.IdOf(c))) || IsOver)
            return new Comparison(null, differences) { Unread = unread };

        List<RealRound> rounds = Follow();
        CombatManager.Instance.TurnEnded += Look;

        try
        {
            EndTurn();
            Compare("before the next turn", ends, false);
            differences.AddRange(rounds.SelectMany(r => r.Differences(players.All(p => p.Creature.IsDead))));
        }
        finally
        {
            CombatManager.Instance.TurnEnded -= Look;
            rounds.ForEach(r => r.Dispose());
        }

        return new Comparison(null, differences) { Unread = unread, Receipts = rounds.Count };

        void Look(CombatState _)
        {
            if (combat.CurrentSide == CombatSide.Player)
                end ??= new ForecastEnd(combat, true);
        }

        // Nobody says how the round ends for a creature that is marked.
        IReadOnlySet<CreatureId> Open(bool withPowers)
        {
            return withPowers
                ? new HashSet<CreatureId>()
                : creatures.Where(c => end?.Knows(c) == false).Select(CreatureMap.IdOf).Union(marked).ToHashSet();
        }

        string Real(bool withPowers)
        {
            IReadOnlySet<CreatureId> open = Open(withPowers);
            return players.All(p => IsDead(p.Creature))
                ? DEAD
                : string.Join(
                    ", ",
                    creatures.Select(c => open.Contains(CreatureMap.IdOf(c)) ? "?" :
                        IsDead(c) ? DEAD :
                        end is null ? Text(c, withPowers) : Text(end[c], withPowers)
                    )
                );

            bool IsDead(Creature creature)
            {
                return end is null ? died.Contains(creature) : !end[creature].IsAlive;
            }
        }

        // The game stops when the last player dies, and the forecast goes on to count how far short you fall.
        void Compare(string when, IEnumerable<Ledger> forecasts, bool withPowers)
        {
            List<CreatureId> all = players.Select(p => CreatureMap.IdOf(p.Creature)).ToList();
            IReadOnlySet<CreatureId> open = Open(withPowers);
            string real = Real(withPowers);
            List<string> expected = forecasts
                .Select(l =>
                    !all.Exists(p => l[p].IsAlive)
                        ? DEAD
                        : string.Join(", ", l.Creatures.Select(c => open.Contains(c.Id) ? "?" : Text(c, withPowers)))
                )
                .Distinct()
                .ToList();
            // The rest of the round goes on without a player who dies, which is in doubt here.
            if (expected.Contains(real)
                || (all.Exists(open.Contains) && expected.Append(real).Contains(DEAD)))
                return;

            // A truncated forecast leaves out its least likely outcomes, which the game can still pick.
            if (result.Truncated)
                unread.Add("the least likely outcomes");
            else
                differences.Add($"{when}: forecast {string.Join(" or ", expected)}, but the game has {real}");
        }
    }

    /// <summary>
    ///     Plays the round, and fails unless the forecast was whole and right, and you end on
    ///     <paramref name="hp"/> when it is given.
    /// </summary>
    public void AssertRight(int? hp = null)
    {
        Comparison comparison = Play();
        comparison.Differences.ShouldBeEmpty();
        comparison.Unread.ShouldBeEmpty();
        if (hp is not null)
            You.CurrentHp.ShouldBe(hp.Value);
    }

    /// <summary>
    ///     Forecasts the rest of the round again, and starts to follow the receipt of each creature,
    ///     unless the forecast leaves something out.
    /// </summary>
    private List<RealRound> Follow()
    {
        ForecastResult? result = Forecast();
        return result?.Creatures.Values.All(c => c.NotPreviewed.Count == 0) == true
            ? combat
                .Creatures.Select(c => (Creature: c, Id: CreatureMap.IdOf(c)))
                .Select((c, i) => new RealRound(
                        combat,
                        c.Creature,
                        result.For(c.Id),
                        result.Receipts[c.Id],
                        result.Outcomes.SelectMany(o => o.Trails![i].All).Select(t => t.Trail).Distinct().ToList()
                    )
                )
                .ToList()
            : [];
    }

    /// <summary>
    ///     Runs the whole forecast of the round after <paramref name="card"/>, aimed at
    ///     <paramref name="target"/> when it needs one.
    /// </summary>
    public ForecastRun Preview(CardModel card, Creature? target = null)
    {
        KnownAnswers.EndMoment();
        return PreviewNext(card, target);
    }

    /// <summary>
    ///     Runs the same while nothing has changed since the last forecast, as when the player looks from
    ///     one card to the next.
    /// </summary>
    public ForecastRun PreviewNext(CardModel card, Creature? target = null)
    {
        ForecastRun run = Continue(card, target);
        run.Advance(TimeSpan.MaxValue);
        return run;
    }

    /// <summary>
    ///     Starts a forecast as the game's frames do, with what takes long read on the background thread.
    ///     It waits for that thread without sleeping, because Windows can turn each sleep into 15 ms.
    /// </summary>
    private ForecastRun Start(CardModel? card, Creature? target, params IEffectReader[] extra)
    {
        KnownAnswers.EndMoment();
        return Continue(card, target, extra);
    }

    private ForecastRun Continue(CardModel? card, Creature? target, params IEffectReader[] extra)
    {
        ForecastRun? run = null;

        for (int i = 0; i < 100 && !TryStart(); i++)
        {
            SpinWait wait = new();

            while (KnownAnswers.AreComing())
                wait.SpinOnce(-1);
        }

        return run ?? throw new InvalidOperationException("The background thread never found every answer.");

        bool TryStart()
        {
            return KnownAnswers.TryWith(() => run = ForecastService.Start(Me.RunState, combat, card, target, extra));
        }
    }

    /// <summary>
    ///     Forecasts the round, or returns <see langword="null"/> when it can't.
    /// </summary>
    public ForecastResult? Forecast(params IEffectReader[] extra)
    {
        ForecastRun run = Start(null, null, extra);
        run.Advance(TimeSpan.MaxValue);
        return run.Result;
    }

    /// <summary>
    ///     Runs what the game put off until it has started another turn since <paramref name="before"/>
    ///     turns, because it gives other work a chance to run between the two sides' turns.
    /// </summary>
    private void WaitForTurn(int before)
    {
        later.Run();
        bool started = CombatManager.Instance.ShouldSkipCombatEffect
            || (TurnsStarted > before
                && RunManager.Instance.ActionQueueSynchronizer.CombatState == ActionSynchronizerCombatState.PlayPhase);
        if (!started || HasStopped())
            Stop();
    }

    private void Stop()
    {
        Dispose();
        throw new GameStoppedException(string.Join("\n", Headless.Problems));
    }

    /// <summary>
    ///     Whether the game's code has failed. It always does once it has won the fight, because there is
    ///     no room to leave, so only what a model's own code throws counts then.
    /// </summary>
    private static bool HasStopped()
    {
        return Headless.Problems.Any(p => p.Contains("Exception", StringComparison.Ordinal)
            && (!CombatManager.Instance.IsOverOrEnding || p.Contains("Core.Models.Monsters.", StringComparison.Ordinal))
        );
    }

    private static void Run(Func<PlayerChoiceContext, Task> command)
    {
        Task task = command(new BlockingPlayerChoiceContext());
        if (task.Exception is not null)
            throw new GameStoppedException($"{task.Exception.InnerException}");

        if (!task.IsCompletedSuccessfully)
            throw new InvalidOperationException("The set-up didn't finish at once.");
    }

    private static string Text(Creature creature, bool withPowers)
    {
        IEnumerable<KeyValuePair<string, int>> powers = creature
            .Powers.GroupBy(PowerKeys.Of)
            .Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(p => p.Amount)));
        return Text(creature.CurrentHp, creature.MaxHp, creature.Block, withPowers ? powers : []);
    }

    private static string Text(CreatureState creature, bool withPowers)
    {
        return Text(
            creature.Hp,
            creature.MaxHp,
            creature.Block,
            withPowers ? creature.Powers.Where(p => !PowerKeys.IsNote(p.Key)) : []
        );
    }

    private static string Text(int hp, int maxHp, int block, IEnumerable<KeyValuePair<string, int>> powers)
    {
        // Nothing reads the block or powers of the dead.
        if (hp <= 0)
            return DEAD;

        IEnumerable<string> held = powers
            .Where(p => p.Value != 0)
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $" {p.Key} {p.Value}");
        return $"{hp}/{maxHp} HP {block} block{string.Concat(held)}";
    }

    /// <summary>
    ///     What the co-op checksum covers, which the forecast must leave as it was.
    /// </summary>
    private byte[] SyncedState()
    {
        PacketWriter writer = new() { WarnOnGrow = false };
        writer.Write(NetFullCombatState.FromRun(Me.RunState, null));
        writer.ZeroByteRemainder();
        return writer.Buffer.AsSpan(0, writer.BytePosition).ToArray();
    }

    /// <summary>
    ///     Hosts a co-op fight whose other players never answer, so the game waits for every player to end
    ///     their turn.
    /// </summary>
    private sealed class Host : NetSingleplayerGameService, INetGameService
    {
        NetGameType INetGameService.Type => NetGameType.Host;
    }

    /// <summary>
    ///     Keeps the work that the game puts off, so that all of it runs on the test's own thread.
    /// </summary>
    private sealed class Later : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Work, object? State)> work = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            work.Enqueue((d, state));
        }

        public void Run()
        {
            while (work.TryDequeue(out (SendOrPostCallback Work, object? State) next))
                next.Work(next.State);
        }
    }

    /// <summary>
    ///     Keeps each state the fight may be in once the card has been played.
    /// </summary>
    private sealed class AfterCard : IEffectReader
    {
        public List<Ledger> Seen { get; } = [];

        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
        {
            // The player with the card always comes before the last creature.
            if (step == RoundStep.CardPlay && actor == ledger.Creatures[^1].Id)
                Seen.Add(ledger);

            return [];
        }
    }
}

/// <summary>
///     The game's own code failed, as it does when a player holds a power made for one monster.
/// </summary>
internal sealed class GameStoppedException(string message) : Exception(message);

/// <summary>How a forecast compared with the game.</summary>
/// <param name="Refused">
///     The card or power that couldn't be worked out, so there was no forecast to compare.
/// </param>
/// <param name="Differences">Where the forecast was wrong.</param>
internal sealed record Comparison(string? Refused, IReadOnlyList<string> Differences)
{
    /// <summary>
    ///     What the forecast marks as left out. The creatures it marks aren't compared after the round.
    /// </summary>
    public IReadOnlyList<string> Unread { get; init; } = [];

    /// <summary>
    ///     How many receipts were compared, one for each creature.
    /// </summary>
    public int Receipts { get; init; }
}
