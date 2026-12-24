using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using HarmonyLib;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Display;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Sets the HP and block of one of the fixed boards that show how the display looks, and shows its
///     hand-written forecast in place of the real one for the rest of the fight. The script starts the
///     fight and adds the powers first. In co-op the host is the one the board calls you.
/// </summary>
public sealed class BoardConsoleCmd : AbstractConsoleCmd
{
    private static ICombatState? boardCombat;
    private static IReadOnlyDictionary<CreatureId, CreatureForecast>? boardForecasts;
    private static IReadOnlyDictionary<CreatureId, CreatureForecast>? withoutCard;

    /// <inheritdoc/>
    public override string CmdName => "board";

    /// <inheritdoc/>
    public override string Args => "<0-9>";

    /// <inheritdoc/>
    public override string Description => "Sets up one of the fixed boards and shows its forecast.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (issuingPlayer?.Creature.CombatState is not
                { } combat
            || args.Length != 1
            || !int.TryParse(args[0], out int board)
            || board is < 0 or > 9)
            return new CmdResult(false, $"Usage, during a fight: {CmdName} {Args}");

        List<Creature> creatures = InBoardOrder(combat);

        foreach ((Creature creature, (int hp, int maxHp, int block)) in creatures.Zip(States(board)))
        {
            creature.SetMaxHpInternal(maxHp);
            creature.SetCurrentHpInternal(hp);
            creature.LoseBlockInternal(creature.Block);
            creature.GainBlockInternal(block);
        }

        if (DriverEntry.HasDisplay)
            ShowForecasts(combat, creatures, board);

        return new CmdResult(
            board is 3 or 4 ? ChannelOrbs(combat.Players[0]) : Task.CompletedTask,
            true,
            $"Board {board}."
        );
    }

    /// <summary>
    ///     Shows the board after a card that does <paramref name="effect"/> for <paramref name="amount"/>,
    ///     or lets go of the card when the effect is <c>off</c>.
    /// </summary>
    internal static void Hover(string effect, int amount)
    {
        if (boardCombat is null || boardForecasts is null)
            return;

        withoutCard ??= boardForecasts;
        CreatureId target
            = CreatureMap.IdOf(InBoardOrder(boardCombat)[effect == "hit" ? boardCombat.Players.Count : 0]);
        HpOutcome before = withoutCard[target].Likeliest;
        int blocked = before.HpLosses.Where(l => l.Source == HpLoss.ATTACK).Sum(l => int.Min(l.Amount, amount));
        HpOutcome after = effect == "block"
            ? before with
            {
                Hp = before.Hp + blocked,
                BlockArriving = before.BlockArriving + amount,
                HpLosses = before
                    .HpLosses.Select(l => l.Source == HpLoss.ATTACK ? l with { Amount = l.Amount - blocked } : l)
                    .ToList(),
            }
            : before with
            {
                Hp = before.Hp - amount, HpLosses = [.. before.HpLosses, new HpLoss(Id<StrikeIronclad>(), amount)],
            };

        boardForecasts = effect == "off"
            ? withoutCard
            : new Dictionary<CreatureId, CreatureForecast>(withoutCard) { [target] = Odds(after) };
        ForecastDisplay.Show(boardForecasts, effect == "off" ? null : withoutCard);
        if (effect == "off")
            withoutCard = null;
    }

    /// <summary>
    ///     Lists the players, then their summons, then the enemies from left to right.
    /// </summary>
    private static List<Creature> InBoardOrder(ICombatState combat)
    {
        return
        [
            .. combat.Players.OrderBy(p => p.NetId).Select(p => p.Creature), .. combat.Creatures.Where(c => c is
                {
                    Side: CombatSide.Player, IsPlayer: false,
                }
            ),
            .. combat.Enemies.OrderBy(e => NCombatRoom.Instance!.GetCreatureNode(e)!.GlobalPosition.X),
        ];
    }

    private static (int Hp, int MaxHp, int Block)[] States(int board)
    {
        (int, int, int)[] crowd = [(18, 18, 0), (6, 21, 0), (150, 150, 15), (17, 17, 0), (3, 23, 0)];
        return board switch
        {
            0 => [(80, 80, 14), (44, 44, 0)],
            2 => [(80, 80, 14), (72, 72, 0)],
            3 => [(80, 80, 0), .. crowd],
            4 => [(20, 80, 0), .. crowd],
            5 => [(9, 80, 3), (44, 44, 0)],
            6 => [(64, 70, 0), (14, 80, 0), (57, 75, 11)],
            9 => [(60, 73, 18), (40, 69, 0), (47, 70, 19), (7, 7, 0), (487, 579, 0)],
            _ => [(80, 80, 5), (44, 44, 0)],
        };
    }

    private static async Task ChannelOrbs(Player player)
    {
        await OrbCmd.AddSlots(player, 3);
        for (int i = player.PlayerCombatState!.OrbQueue.Orbs.Count; i < 2; i++)
            await OrbCmd.Channel<LightningOrb>(new BlockingPlayerChoiceContext(), player);
    }

    private static void ShowForecasts(ICombatState combat, List<Creature> creatures, int board)
    {
        if (boardCombat is null)
        {
            new Harmony("VanillaPlusUI.Driver.Board").Patch(
                AccessTools.Method(typeof(ForecastDisplay), nameof(ForecastDisplay.Show)),
                new HarmonyMethod(typeof(BoardConsoleCmd), nameof(BeforeShow))
            );
        }

        boardCombat = combat;
        withoutCard = null;
        boardForecasts = creatures.Zip(Forecasts(board)).ToDictionary(p => CreatureMap.IdOf(p.First), p => p.Second);
        ForecastFeed.Restart();
    }

    /// <summary>
    ///     Swaps each real forecast of the board's fight for the hand-written one.
    /// </summary>
    private static void BeforeShow(ref IReadOnlyDictionary<CreatureId, CreatureForecast>? forecasts)
    {
        Player? me = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState());
        if (forecasts is not null && ReferenceEquals(boardCombat, me?.Creature.CombatState))
            forecasts = boardForecasts;
    }

    /// <summary>
    ///     Describes each creature's round, in the order of <see cref="InBoardOrder"/>.
    /// </summary>
    private static CreatureForecast[] Forecasts(int board)
    {
        string lightning = Id<LightningOrb>();
        CreatureForecast[] crowd =
        [
            Odds(new HpOutcome(18, 0.64, []), Lose(18, 0.32, (lightning, 3)), Lose(18, 0.04, (lightning, 6))),
            new([new HpOutcome(0, 1d, [new HpLoss(Id<PoisonPower>(), 6)], Overkill: 1)], 1d), Odds(Lose(150)),
            Odds(Lose(17, 1d, (Id<DoomPower>(), 17))), new([Lose(3, 0.64), Lose(3, 0.36, (lightning, 3))], 0.36),
        ];

        return board switch
        {
            0 => [Odds(Lose(80)), Odds(Lose(44))],
            1 => [Odds(Attacked(80, 7)), Odds(Lose(44))],
            2 =>
            [
                Odds(Lose(80, 1d, (HpLoss.ATTACK, 6), (Id<PoisonPower>(), 3)) with { BlockArriving = 4 }),
                Odds(Lose(72, 1d, (Id<PoisonPower>(), 9))),
            ],
            3 => [Odds(Attacked(80, 27, 0.64), Attacked(80, 11, 0.36)), .. crowd],
            4 => [Odds(Attacked(20, 27, 0.64), Attacked(20, 11, 0.36)), .. crowd],
            5 => [Odds(Attacked(9, 15)), Odds(Lose(44))],
            6 => [Odds(Attacked(64, 21)), Odds(Attacked(14, 15)), Odds(Lose(57) with { BlockArriving = 4 })],
            // The relic and the power stand in for ones from another mod.
            7 =>
            [
                Odds(Attacked(80, 7)) with { NotPreviewed = [Id<ScreamingFlagon>()] },
                Odds(Lose(44)) with { NotPreviewed = [Id<RitualPower>()] },
            ],
            8 => [Odds(Attacked(80, 4)), Odds(Lose(44, 1d, (Id<StrikeIronclad>(), 6)))],
            _ => [Odds(Lose(60)), Odds(Attacked(40, 17)), Odds(Lose(47)), Odds(Lose(7)), Odds(Lose(487))],
        };
    }

    private static CreatureForecast Odds(params HpOutcome[] outcomes)
    {
        return new CreatureForecast(outcomes);
    }

    private static HpOutcome Attacked(int hp, int damage, double chance = 1d)
    {
        int past = int.Max(0, damage - hp);
        return Lose(hp, chance, (HpLoss.ATTACK, int.Min(hp, damage))) with { Overkill = past, AttackOverkill = past };
    }

    private static HpOutcome Lose(int hp, double chance = 1d, params (string Source, int Amount)[] losses)
    {
        return new HpOutcome(
            hp - losses.Sum(l => l.Amount),
            chance,
            losses.Select(l => new HpLoss(l.Source, l.Amount)).ToList()
        );
    }

    private static string Id<T>() where T : AbstractModel
    {
        return ModelDb.GetId<T>().ToString();
    }
}
