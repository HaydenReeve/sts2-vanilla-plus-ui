using System;
using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Sets the HP and block of one of the fixed boards that show how the display looks, and shows its
///     hand-written forecast in place of the real one for the rest of the fight. The script starts the
///     fight and adds the powers first.
/// </summary>
public sealed class BoardConsoleCmd : AbstractConsoleCmd
{
    private const string BOARDS = "mixed|defend|weak|might|coop|strike|dies|saved|lost|late|guard|blocked|words";

    private static ShownBoard? board;

    /// <summary>
    ///     The teammates of the co-op board, who are in its list and nowhere else.
    /// </summary>
    private static List<Creature> teammates = [];

    /// <inheritdoc/>
    public override string CmdName => "board";

    /// <inheritdoc/>
    public override string Args => $"<{BOARDS}>";

    /// <inheritdoc/>
    public override string Description => "Sets up one of the fixed boards and shows its forecast.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (issuingPlayer?.Creature.CombatState is not
                { } combat
            || args is not [{ } name]
            || !BOARDS.Split('|').Contains(name))
            return new CmdResult(false, $"Usage, during a fight: {CmdName} {Args}");

        if (name == "coop" && teammates.Count == 0)
            teammates = AddTeammates(issuingPlayer);

        // You, then the enemies from left to right, then the teammates.
        List<Creature> creatures =
        [
            issuingPlayer.Creature,
            .. combat.Enemies.OrderBy(e => NCombatRoom.Instance!.GetCreatureNode(e)!.GlobalPosition.X),
            .. teammates,
        ];
        (BoardRound[] rounds, BoardRound[]? withoutCard, string? card) = Rounds(
            name,
            creatures.Select(CreatureMap.IdOf).ToList()
        );

        if (board is null)
        {
            new Harmony("VanillaPlusUI.Driver.Board").Patch(
                AccessTools.Method(typeof(ForecastDisplay), nameof(ForecastDisplay.Show)),
                new HarmonyMethod(typeof(BoardConsoleCmd), nameof(BeforeShow))
            );
        }

        board = new ShownBoard(combat, Result(rounds), withoutCard is null ? null : Result(withoutCard), card);

        foreach ((Creature creature, BoardRound round) in creatures.Zip(rounds))
        {
            creature.SetMaxHpInternal(round.MaxHp);
            creature.SetCurrentHpInternal(round.Hp);
            creature.LoseBlockInternal(creature.Block);
            creature.GainBlockInternal(round.Block);
        }

        ForecastFeed.Restart();
        return new CmdResult(true, $"Board {name}.");

        ForecastResult Result(BoardRound[] all)
        {
            Dictionary<CreatureId, BoardRound> named = creatures
                .Zip(all)
                .ToDictionary(p => CreatureMap.IdOf(p.First), p => p.Second);
            // The tooltip also reads how each creature ends the round.
            Ledger end = new(
                creatures.Zip(
                    all,
                    (creature, round) => new CreatureState(
                        CreatureMap.IdOf(creature),
                        combat.Enemies.Contains(creature) ? Side.Enemy : Side.Player,
                        round.Forecast.WorstHp,
                        round.MaxHp
                    )
                )
            );
            return new ForecastResult(
                [new Branch(end, 1d)],
                false,
                named.ToDictionary(p => p.Key, p => p.Value.Forecast)
            ) { Receipts = named.ToDictionary(p => p.Key, p => p.Value.Worst) };
        }
    }

    /// <summary>
    ///     Puts you and two made-up players in the co-op list. The run knows nothing of them.
    /// </summary>
    private static List<Creature> AddTeammates(Player me)
    {
        const int ROW = 68;
        const uint FIRST_ID = 1_000;

        List<Player> party =
        [
            me, Player.CreateForNewRun<Ironclad>(me.UnlockState, 1000),
            Player.CreateForNewRun<Regent>(me.UnlockState, 2000),
        ];
        NMultiplayerPlayerStateContainer list = NRun.Instance!.GlobalUi.MultiplayerPlayerContainer;

        for (int i = 0; i < party.Count; i++)
        {
            Creature creature = party[i].Creature;
            creature.CombatId ??= FIRST_ID + (uint)i;
            NMultiplayerPlayerState row = NMultiplayerPlayerState.Create(party[i]);
            list.AddChild(row);
            row.Position = row.Position with { Y = ROW * i };
        }

        list.ShowImmediately();
        return party.Skip(1).Select(p => p.Creature).ToList();
    }

    /// <summary>
    ///     Swaps each real forecast of the board's fight for the hand-written one.
    /// </summary>
    private static void BeforeShow(
        ref ForecastResult? forecast,
        ref ForecastResult? withoutCard,
        ref string? cardId,
        ref Refusal? refused
    )
    {
        Player? me = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState());
        if (forecast is null
            || board is not
                { } shown
            || !ReferenceEquals(shown.Combat, me?.Creature.CombatState))
            return;

        (forecast, withoutCard, cardId, refused) = (shown.Forecast, shown.WithoutCard, shown.Card, null);
    }

    /// <summary>
    ///     Describes the round of each creature on a board, with the hovered card and without it. The
    ///     numbers are those of the mockups that the display is compared with.
    /// </summary>
    private static (BoardRound[] Rounds, BoardRound[]? WithoutCard, string? Card) Rounds(
        string name,
        IReadOnlyList<CreatureId> ids
    )
    {
        string defend = Id<DefendIronclad>();
        string strike = Id<StrikeIronclad>();
        string lightning = Id<LightningOrb>();
        string plating = Id<PlatingPower>();
        string poison = Id<PoisonPower>();
        Modifier vulnerable = new(Id<VulnerablePower>(), 4);
        Modifier weak = new(Id<WeakPower>(), -3);
        const ReceiptMoment start = ReceiptMoment.PlayerTurnStart;

        BoardRound beast = new BoardRound(72, 72).Hurt(poison, 9, ReceiptMoment.EnemyTurnStart);
        BoardRound nibbit = new(44, 44);

        return name switch
        {
            "mixed" => ([Mixed(false), beast], null, null),
            "defend" => ([Mixed(true), beast], [Mixed(false), beast], defend),
            "dies" => ([Dies(false), beast], null, null),
            "saved" => ([Dies(true), beast], [Dies(false), beast], defend),
            "weak" => (
            [
                new BoardRound(80, 80, 5).Hit(ids[1], 12, 1, weak), nibbit.Hurt(strike, 6, ReceiptMoment.PlayerTurnEnd),
            ], [new BoardRound(80, 80, 5).Hit(ids[1], 12), nibbit], strike),
            "might" => (
            [
                new BoardRound(20, 80).Hit(ids[3], 11).Hit(ids[5], 16).Maybe(0.64).Or(9, 0.36),
                new BoardRound(18, 18).Hurt(lightning, 3, ReceiptMoment.PlayerTurnEnd).Maybe(0.36).Or(18, 0.64),
                new BoardRound(6, 21).Hurt(poison, 7, ReceiptMoment.EnemyTurnStart) with { DeathBeforeActing = 1d },
                new BoardRound(150, 150, 15),
                new BoardRound(17, 17).Hurt(Id<DoomPower>(), 17, ReceiptMoment.EnemyTurnEnd),
                new BoardRound(3, 23).Hurt(lightning, 3, ReceiptMoment.PlayerTurnEnd).Maybe(0.36).Or(3, 0.64) with
                {
                    DeathBeforeActing = 0.36,
                },
            ], null, null),
            "guard" => ([new BoardRound(80, 80, 30).Hit(ids[1], 12, 2).Clear().Hurt(poison, 3, start), nibbit], null,
                null),
            "blocked" => ([new BoardRound(31, 75, 8).Gain(Id<FrostOrb>(), 4).Hit(ids[1], 6).Clear(), nibbit], null,
                null),
            "late" => (
            [
                new BoardRound(46, 80, 12) { NotPreviewed = [Id<EmotionChip>()] }
                    .Gain(plating, 4)
                    .Gain(Id<FrostOrb>(), 6)
                    .Hurt(Id<Burn>(), 2, ReceiptMoment.PlayerTurnEnd)
                    .Hurt("MONSTER.NO_SUCH_THING", 3, ReceiptMoment.PlayerTurnEnd)
                    .Hit(ids[1], 14, 1, new Modifier(Id<StrengthPower>(), 4), weak with { Share = -5 })
                    .Hit(ids[1], 5, 4)
                    .Hit(ids[1], 11)
                    .Clear()
                    .Hurt(poison, 3, start),
                nibbit,
            ], null, null),
            "words" => (
            [
                new BoardRound(46, 80) { NotPreviewed = [Id<EmotionChip>(), "MONSTER.NO_SUCH_THING"] }
                    .Gain(plating, 4)
                    .Hurt(poison, 2, ReceiptMoment.EnemyTurnStart)
                    .Hit(ids[1], 14)
                    .Hit(ids[1], 5)
                    .Maybe(0.64)
                    .Hurt(Id<ConstrictPower>(), 3, ReceiptMoment.EnemyTurnEnd)
                    .Hurt(poison, 3, start)
                    .Or(29, 0.36),
                nibbit,
            ], null, null),
            "strike" => (Crowd(20, true), Crowd(20, false), strike),
            "lost" => (Crowd(9, true), Crowd(9, false), strike),
            _ => (
            [
                new BoardRound(64, 70).Hit(
                    ids[1],
                    17,
                    1,
                    new Modifier(Id<WeakPower>(), -2),
                    new Modifier(Id<VulnerablePower>(), 6)
                ),
                new BoardRound(73, 85), new BoardRound(75, 92), new BoardRound(82, 82),
                new BoardRound(14, 80).Hit(ids[1], 15), new BoardRound(57, 75, 11).Gain(plating, 4).Hit(ids[1], 15),
            ], null, null),
        };

        BoardRound Mixed(bool withCard)
        {
            BoardRound now = new(80, 80, 14);
            return (withCard ? now.Gain(defend, 5) : now)
                .Gain(plating, 4)
                .Hit(ids[1], 8, 2, vulnerable)
                .Clear()
                .Hurt(poison, 3, start);
        }

        BoardRound Dies(bool withCard)
        {
            BoardRound now = new(60, 80, 14);
            return (withCard ? now.Gain(defend, 5) : now)
                .Gain(plating, 4)
                .Hit(ids[1], 50, 1, vulnerable with { Share = 25 })
                .Clear()
                .Hurt(poison, 3, start);
        }

        // Strike kills the last enemy before it can attack.
        BoardRound[] Crowd(int hp, bool withCard)
        {
            BoardRound you = new BoardRound(hp, 80).Hit(ids[3], 11);
            return
            [
                withCard ? you : you.Hit(ids[5], 16), new BoardRound(18, 18),
                new BoardRound(6, 21).Hurt(poison, 7, ReceiptMoment.EnemyTurnStart) with { DeathBeforeActing = 1d },
                new BoardRound(150, 150, 15),
                new BoardRound(17, 17).Hurt(Id<DoomPower>(), 17, ReceiptMoment.EnemyTurnEnd),
                withCard
                    ? new BoardRound(3, 23).Hurt(strike, 6, ReceiptMoment.PlayerTurnEnd) with
                    {
                        DeathBeforeActing = 1d,
                    }
                    : new BoardRound(3, 23),
            ];
        }
    }

    private static string Id<T>() where T : AbstractModel
    {
        return ModelDb.GetId<T>().ToString();
    }

    /// <summary>
    ///     The board on show. It is a class, because a field with a tuple of the mod's types would stop
    ///     the driver from loading in a copy of the game without the mod.
    /// </summary>
    private sealed record ShownBoard
        (ICombatState Combat, ForecastResult Forecast, ForecastResult? WithoutCard, string? Card);
}

/// <summary>
///     The worst way a round can go for one creature on a board, written down hit by hit.
/// </summary>
internal sealed record BoardRound(int Hp, int MaxHp, int Block = 0)
{
    private IReadOnlyList<ReceiptLine> Lines { get; init; } = [];

    private IReadOnlyList<HpOutcome> Others { get; init; } = [];

    /// <inheritdoc cref="CreatureForecast.DeathBeforeActingChance"/>
    public double DeathBeforeActing { get; init; }

    /// <summary>The receipt of the round.</summary>
    public Receipt Worst => new(Hp, Block, Lines);

    /// <summary>
    ///     The forecast of the round, with every other way it can go.
    /// </summary>
    public CreatureForecast Forecast
    {
        get
        {
            HpOutcome worst = new(
                HpLeft,
                1d - Others.Sum(o => o.Chance),
                Lines.Where(l => l.HpChange < 0).Select(l => new HpLoss(l.Source, -l.HpChange)).ToList(),
                Lines.Where(l => l.Event == ReceiptEvent.BlockGained).Sum(l => l.BlockChange),
                Lines.Sum(l => l.Overkill)
            );
            return new CreatureForecast([worst, .. Others], DeathBeforeActing) { NotPreviewed = NotPreviewed };
        }
    }

    private int BlockLeft => Lines.Count == 0 ? Block : Lines[^1].BlockAfter;
    private int HpLeft => Lines.Count == 0 ? Hp : Lines[^1].HpAfter;

    /// <inheritdoc cref="CreatureForecast.NotPreviewed"/>
    public IReadOnlyList<string> NotPreviewed { get; init; } = [];

    /// <summary>
    ///     Adds block that <paramref name="source"/> gives as your turn ends.
    /// </summary>
    public BoardRound Gain(string source, int block)
    {
        return With(ReceiptMoment.PlayerTurnEnd, ReceiptEvent.BlockGained, source, block, 0, block);
    }

    /// <summary>
    ///     Takes off whatever block is left as your turn starts.
    /// </summary>
    public BoardRound Clear()
    {
        return BlockLeft == 0
            ? this
            : With(ReceiptMoment.PlayerTurnStart, ReceiptEvent.BlockCleared, null, 0, 0, -BlockLeft);
    }

    /// <summary>
    ///     Adds an attack that hits <paramref name="times"/> times.
    /// </summary>
    public BoardRound Hit(CreatureId dealer, int amount, int times = 1, params Modifier[] modifiers)
    {
        int damage = (amount + modifiers.Sum(m => m.Share)) * times;
        int blocked = Math.Min(BlockLeft, damage);
        BoardRound hit = With(
            ReceiptMoment.EnemyActions,
            ReceiptEvent.Hit,
            HpLoss.ATTACK,
            amount,
            damage - blocked,
            -blocked
        );
        // A lambda would keep the dealer in a field. A field with one of the mod's structs stops the driver from
        // loading without the mod.
        ReceiptLine line = hit.Lines[^1] with { Dealer = dealer, Times = times, Modifiers = modifiers };
        return hit with { Lines = [.. hit.Lines.SkipLast(1), line] };
    }

    /// <summary>
    ///     Makes the last thing added happen only with <paramref name="chance"/>.
    /// </summary>
    public BoardRound Maybe(double chance)
    {
        return WithLast(l => l with { Chance = chance });
    }

    /// <summary>Adds HP lost that no block stops.</summary>
    public BoardRound Hurt(string source, int amount, ReceiptMoment moment)
    {
        return With(moment, ReceiptEvent.Hit, source, amount, amount, 0);
    }

    /// <summary>
    ///     Adds another HP that the creature can end on.
    /// </summary>
    public BoardRound Or(int hp, double chance)
    {
        return this with { Others = [.. Others, new HpOutcome(hp, chance, [new HpLoss(HpLoss.ATTACK, Hp - hp)])] };
    }

    private BoardRound WithLast(Func<ReceiptLine, ReceiptLine> change)
    {
        return this with { Lines = [.. Lines.SkipLast(1), change(Lines[^1])] };
    }

    private BoardRound With(
        ReceiptMoment moment,
        ReceiptEvent happened,
        string? source,
        int amount,
        int cost,
        int block
    )
    {
        int lost = Math.Min(HpLeft, cost);
        return this with
        {
            Lines =
            [
                .. Lines,
                new ReceiptLine(moment, happened, source, amount)
                {
                    HpChange = -lost,
                    Overkill = cost - lost,
                    BlockChange = block,
                    HpAfter = HpLeft - lost,
                    BlockAfter = BlockLeft + block,
                },
            ],
        };
    }
}
