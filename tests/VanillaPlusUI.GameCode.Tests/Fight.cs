using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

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
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     A fight in the game's own code. Set it up, then <see cref="Play"/> forecasts the round, plays
///     it for real, and says where the two differ.
/// </summary>
internal sealed class Fight : IDisposable
{
    private readonly CombatState combat;
    private readonly IReadOnlyList<Player> players;

    public Creature You => players[0].Creature;

    public Player Me => players[0];

    /// <summary>The other players.</summary>
    public IEnumerable<Creature> Others => players.Skip(1).Select(p => p.Creature);

    public IReadOnlyList<Creature> Enemies => combat.Enemies;

    /// <summary>
    ///     Starts a fight against enemies that each attack once a turn for <paramref name="damage"/>, on
    ///     the players' first turn, with 80 HP a player, 40 HP an enemy, 10 energy, and no cards or
    ///     relics.
    /// </summary>
    public Fight(int enemies = 1, int damage = 10, int playerCount = 1)
    {
        Headless.Start();
        players = Enumerable
            .Range(1, playerCount)
            .Select(id => Player.CreateForNewRun<Deprived>(UnlockState.all, (ulong)id))
            .ToList();
        RunState run = RunState.CreateForTest(players, seed: "FORECAST");
        RunManager.Instance.SetUpTest(run, new NetSingleplayerGameService());
        RunManager.Instance.Launch();

        combat = new CombatState(ModelDb.Encounter<MockMonsterEncounter>().ToMutable(), run);

        foreach (Player player in players)
        {
            player.MaxEnergy = 10;
            combat.AddPlayer(player);
        }

        for (int i = 0; i < enemies; i++)
        {
            MockAttackMonster monster = (MockAttackMonster)ModelDb.Monster<MockAttackMonster>().ToMutable();
            monster.DamageToDeal = damage;
            combat.AddCreature(combat.CreateCreature(monster, CombatSide.Enemy, null));
        }

        CombatManager.Instance.SetUpCombat(combat);
        CombatManager.Instance.AfterCombatRoomLoaded();
        foreach (Creature creature in combat.Creatures)
            SetHp(creature, creature.IsPlayer ? 80 : 40, creature.IsPlayer ? 80 : 40);

        WaitForTurn(1);
    }

    public void Dispose()
    {
        RunManager.Instance.CleanUp();
    }

    public static void SetHp(Creature creature, int hp, int maxHp)
    {
        creature.SetMaxHpInternal(maxHp);
        creature.SetCurrentHpInternal(hp);
    }

    public Fight Give(Creature creature, Type power, int amount)
    {
        ModelDb.GetById<PowerModel>(ModelDb.GetId(power)).ToMutable().ApplyInternal(creature, amount, true);
        return this;
    }

    public Fight Give<T>(Creature creature, int amount) where T : PowerModel
    {
        return Give(creature, typeof(T), amount);
    }

    public Fight GiveRelic(Type relic)
    {
        Me.AddRelicInternal(ModelDb.GetById<RelicModel>(ModelDb.GetId(relic)).ToMutable(), silent: true);
        return this;
    }

    /// <summary>Puts a new card in one of your piles.</summary>
    public CardModel Add(PileType pile, Type card)
    {
        CardModel added = combat.CreateCard(ModelDb.GetById<CardModel>(ModelDb.GetId(card)), Me);
        pile.GetPile(Me).AddInternal(added);
        return added;
    }

    /// <summary>
    ///     Gives you <paramref name="slots"/> orb slots and puts an orb in the first empty one.
    /// </summary>
    public Fight AddOrb(Type orb, int slots)
    {
        OrbQueue queue = Me.PlayerCombatState!.OrbQueue;
        queue.AddCapacity(slots - queue.Capacity);
        Run(c => OrbCmd.Channel(c, ModelDb.GetById<OrbModel>(ModelDb.GetId(orb)).ToMutable(), Me));
        return this;
    }

    public Fight SummonOsty(int hp)
    {
        Run(c => OstyCmd.Summon(c, Me, hp, null));
        return this;
    }

    /// <summary>
    ///     Plays a card for real, without a forecast.
    /// </summary>
    public void PlayNow(CardModel card, Creature? target)
    {
        if (!card.TryManualPlay(target))
            throw new InvalidOperationException($"{card.Id} can't be played.");
    }

    /// <summary>
    ///     Forecasts the round, with <paramref name="card"/> played on <paramref name="target"/> when
    ///     there is one, then plays the same round for real and compares every creature after the card and
    ///     at the start of the next turn.
    /// </summary>
    public Comparison Play(CardModel? card = null, Creature? target = null)
    {
        byte[] before = SyncedState();
        AfterCard spy = new();
        ForecastRun run = ForecastService.Start(Me.RunState, combat, card, target, [spy]);
        run.Advance(TimeSpan.MaxValue);
        if (!before.AsSpan().SequenceEqual(SyncedState()))
            return new Comparison(null, ["the forecast changed the fight"]);

        if (run.Result is not
            { } result)
            return new Comparison(run.NotPreviewed ?? "too much work", []);

        List<string> differences = [];
        IReadOnlyList<Creature> creatures = combat.Creatures.ToList();
        List<Ledger> ends = result.Outcomes.Select(o => o.Ledger).ToList();

        if (card is not null)
        {
            PlayNow(card, target);
            Compare("after the card", spy.Seen.Count > 0 ? spy.Seen : ends, true);
        }

        string[] unread = result.Creatures.Values.SelectMany(c => c.NotPreviewed).Distinct().ToArray();
        if (unread.Length > 0 || CombatManager.Instance.IsOverOrEnding)
            return new Comparison(null, differences) { Unread = unread };

        int turn = Me.PlayerCombatState!.TurnNumber;
        foreach (Player player in players)
            CombatManager.Instance.SetReadyToEndTurn(player, false);

        foreach (Player player in players.Skip(1))
            CombatManager.Instance.SetReadyToBeginEnemyTurn(player);

        WaitForTurn(turn + 1);
        Compare("at the next turn", ends, false);
        return new Comparison(null, differences);

        void Compare(string when, IEnumerable<Ledger> forecasts, bool withPowers)
        {
            string real = string.Join(", ", creatures.Select(c => Text(c, withPowers)));
            List<string> expected = forecasts
                .Select(l => string.Join(", ", l.Creatures.Select(c => Text(c, withPowers))))
                .Distinct()
                .ToList();
            if (!expected.Contains(real))
                differences.Add($"{when}: forecast {string.Join(" or ", expected)}, but the game has {real}");
        }
    }

    /// <summary>
    ///     Waits until the game has started your turn, because it gives other work a chance to run between
    ///     the two sides' turns.
    /// </summary>
    private void WaitForTurn(int turn)
    {
        bool started = SpinWait.SpinUntil(
            () => CombatManager.Instance.ShouldSkipCombatEffect
                || HasStopped()
                || (Me.PlayerCombatState?.TurnNumber == turn
                    && RunManager.Instance.ActionQueueSynchronizer.CombatState
                    == ActionSynchronizerCombatState.PlayPhase),
            TimeSpan.FromSeconds(10)
        );

        if (!started || HasStopped())
        {
            Dispose();
            throw new GameStoppedException(string.Join("\n", Headless.Problems));
        }
    }

    private static bool HasStopped()
    {
        return Headless.Problems.Any(p => p.Contains("turn loop died", StringComparison.Ordinal));
    }

    private static void Run(Func<PlayerChoiceContext, Task> command)
    {
        if (!command(new BlockingPlayerChoiceContext()).IsCompletedSuccessfully)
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
        return Text(creature.Hp, creature.MaxHp, creature.Block, withPowers ? creature.Powers : []);
    }

    private static string Text(int hp, int maxHp, int block, IEnumerable<KeyValuePair<string, int>> powers)
    {
        // Nothing reads the block or powers of the dead.
        if (hp <= 0)
            return "dead";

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
    ///     Keeps each state the fight may be in once the card has been played.
    /// </summary>
    private sealed class AfterCard : IEffectReader
    {
        public List<Ledger> Seen { get; } = [];

        public IEnumerable<ForecastEffect> Read(RoundStep step, CreatureId actor, Ledger ledger)
        {
            if (step == RoundStep.PlayerTurnEndVeryEarly && actor == ledger.Creatures.First(c => c.IsAlive).Id)
                Seen.Add(ledger);

            return [];
        }
    }
}

/// <summary>
///     The game's own turn failed, as it does when a player holds a power made for one monster.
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
    ///     What the forecast marks as left out, in which case the round after the card isn't compared.
    /// </summary>
    public IReadOnlyList<string> Unread { get; init; } = [];
}
