using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;

namespace VanillaPlusUI.Core.Receipts;

/// <summary>
///     A finished forecast while the game plays the round it tells. Each change of a creature's HP or
///     block uses up the receipt line that foretold it. A way the round could go is dropped once the
///     game does something else.
/// </summary>
public sealed class RoundInPlay
{
    private readonly Dictionary<CreatureId, Followed> creatures;

    /// <summary>
    ///     The forecast of what is still to come. A creature leaves it once nothing left costs it
    ///     HP or meets its block. It also leaves once the game has done what no way of its round
    ///     foretold.
    /// </summary>
    public ForecastResult Left { get; private set; }

    /// <summary>
    ///     Starts at the beginning of the round that <paramref name="forecast"/> tells. A creature without
    ///     a receipt can't be followed, so nothing is left for it.
    /// </summary>
    public RoundInPlay(ForecastResult forecast)
    {
        Left = forecast with
        {
            Creatures = forecast
                .Creatures.Where(c => forecast.Receipts.ContainsKey(c.Key))
                .ToDictionary(c => c.Key, c => c.Value),
        };
        creatures = forecast.Receipts.ToDictionary(r => r.Key, r => new Followed(r.Value, forecast.For(r.Key)));
    }

    /// <summary>
    ///     Follows <paramref name="id"/> to <paramref name="hp"/> and <paramref name="block"/>, and
    ///     returns whether that changed <see cref="Left"/>. Call it on each change of either. An enemy
    ///     that dies takes the attacks still to come from it along, unless it <paramref name="isMoving"/>,
    ///     because the hit that is under way still lands on everyone.
    /// </summary>
    public bool Follow(CreatureId id, int hp, int block, bool isMoving = false)
    {
        if (!creatures.TryGetValue(id, out Followed? creature) || !creature.Move(hp, block))
            return false;

        return Write((creature.IsGone && !isMoving ? PassAttacksOf(id) : []).Append(id));
    }

    /// <summary>
    ///     Leaves behind the move that <paramref name="enemy"/> has now made, and returns whether
    ///     that changed <see cref="Left"/>. A way with an attack that it didn't land is wrong.
    /// </summary>
    public bool FinishMove(CreatureId enemy)
    {
        List<CreatureId> changed = Pass(l => l.Moment == ReceiptMoment.EnemyActions && l.Dealer == enemy);

        if (creatures.TryGetValue(enemy, out Followed? creature) && creature.Forecast.DeathBeforeActingChance > 0d)
        {
            creature.Forecast = creature.Forecast with { DeathBeforeActingChance = 0d };
            changed.Add(enemy);
        }

        return Write(changed);
    }

    /// <summary>
    ///     Leaves behind everything before <paramref name="moment"/>, and returns whether that changed
    ///     <see cref="Left"/>. A way with something that didn't happen by then is wrong.
    /// </summary>
    public bool Reach(ReceiptMoment moment)
    {
        return Write(Pass(l => l.Moment < moment));
    }

    // Apart from Follow, where the lambda would allocate on every call.
    private List<CreatureId> PassAttacksOf(CreatureId dead)
    {
        return Pass(l => l.Dealer == dead);
    }

    /// <summary>
    ///     Leaves behind every line that <paramref name="isOver"/> names, and returns the creatures that
    ///     had one.
    /// </summary>
    private List<CreatureId> Pass(Func<ReceiptLine, bool> isOver)
    {
        List<CreatureId> changed = [];

        foreach ((CreatureId id, Followed creature) in creatures)
        {
            if (creature.Pass(isOver))
                changed.Add(id);
        }

        return changed;
    }

    /// <summary>
    ///     Writes what is <see cref="Left"/> for the creatures in <paramref name="changed"/>, and returns
    ///     whether any of them was in it.
    /// </summary>
    private bool Write(IEnumerable<CreatureId> changed)
    {
        List<CreatureId> shown = changed.Where(Left.Creatures.ContainsKey).ToList();
        if (shown.Count == 0)
            return false;

        Dictionary<CreatureId, CreatureForecast> forecasts = new(Left.Creatures);
        Dictionary<CreatureId, Receipt> receipts = new(Left.Receipts);

        foreach (CreatureId id in shown)
        {
            forecasts.Remove(id);
            receipts.Remove(id);
            if (creatures[id].Left() is not var (forecast, receipt))
                continue;

            forecasts[id] = forecast;
            receipts[id] = receipt;
        }

        Left = Left with { Creatures = forecasts, Receipts = receipts };
        return true;
    }

    /// <summary>
    ///     One creature, and every way its round can still go.
    /// </summary>
    private sealed class Followed
    {
        /// <summary>
        ///     The chance of the ways that the forecast dropped, so nothing comes to certain while there are
        ///     any.
        /// </summary>
        private readonly double unknown;

        private int block;
        private int hp;
        private Dictionary<Trail, double> ways;

        /// <summary>
        ///     Whether the creature is dead, and nothing brings it back.
        /// </summary>
        public bool IsGone => hp == 0 && !Has(l => l.HpChange > 0);

        /// <summary>
        ///     The forecast of the whole round, but for whether the creature acts.
        /// </summary>
        public CreatureForecast Forecast { get; set; }

        public Followed(Receipt receipt, CreatureForecast forecast)
        {
            (hp, block) = (receipt.Hp, receipt.Block);
            Forecast = forecast;
            ways = new Dictionary<Trail, double>(receipt.Ways);
            unknown = Math.Max(0d, 1d - ways.Values.Sum());
        }

        /// <summary>
        ///     Keeps the ways that go to <paramref name="nextHp"/> and <paramref name="nextBlock"/> now, and
        ///     returns whether the creature was elsewhere. The block of the dead is never read.
        /// </summary>
        public bool Move(int nextHp, int nextBlock)
        {
            if ((hp, block) == (nextHp, nextBlock) || (hp == 0 && nextHp == 0))
                return false;

            (hp, block) = (nextHp, nextBlock);
            Keep(w => w.After(hp, block));
            return true;
        }

        /// <summary>
        ///     Leaves behind the lines that <paramref name="isOver"/> names, and returns whether there were
        ///     any.
        /// </summary>
        public bool Pass(Func<ReceiptLine, bool> isOver)
        {
            if (!Has(isOver))
                return false;

            Keep(w => w.Without(isOver));
            return true;
        }

        /// <summary>
        ///     Returns what is still to come, or <see langword="null"/> when nothing costs HP or meets block,
        ///     or no way is left.
        /// </summary>
        public (CreatureForecast, Receipt)? Left()
        {
            double whole = ways.Values.Sum() + unknown;
            List<HpOutcome> outcomes = ways
                .GroupBy(w => w.Key.EndFrom(hp))
                .Select(end => OutcomeOf(end.Key, end.Sum(w => w.Value) / whole, end.MaxBy(w => w.Value).Key))
                .OrderByDescending(o => Math.Round(o.Chance, 9))
                .ThenBy(o => o.Hp)
                .ToList();
            if (IsGone || (outcomes.TrueForAll(o => o.Loss <= 0) && !Has(l => l.MeetsBlock)))
                return null;

            ReceiptWriter writer = new(hp, block, ways);
            foreach ((Trail way, double chance) in ways)
                writer.Add(way, chance / whole);

            Receipt receipt = writer.Finish();

            // A hit in progress has taken its block, and is still to come as a whole.
            if (receipt.Lines is [{ } next, ..])
            {
                receipt = receipt with
                {
                    Hp = next.HpAfter - next.HpChange, Block = next.BlockAfter - next.BlockChange,
                };
            }

            CreatureForecast left = Forecast with { Outcomes = outcomes };
            return (Has(DiesByItsMove) ? left : left with { DeathBeforeActingChance = 0d }, receipt);
        }

        private static bool DiesByItsMove(ReceiptLine line)
        {
            return line.HpAfter == 0 && line.HpChange < 0 && line.Moment <= ReceiptMoment.EnemyActions;
        }

        private bool Has(Func<ReceiptLine, bool> line)
        {
            return ways.Keys.Any(w => w.Lines.Any(line));
        }

        private void Keep(Func<Trail, Trail?> follow)
        {
            Dictionary<Trail, double> kept = new();

            foreach ((Trail way, double chance) in ways)
            {
                if (follow(way) is
                    { } left)
                    kept[left] = kept.GetValueOrDefault(left) + chance;
            }

            ways = kept;
        }

        private static HpOutcome OutcomeOf(int end, double chance, Trail way)
        {
            return new HpOutcome(
                end,
                chance,
                way
                    .Lines.GroupBy(l => l.Source)
                    .Select(l => new HpLoss(l.Key, -l.Sum(e => e.HpChange)))
                    .Where(l => l.Amount != 0)
                    .ToList(),
                way
                    .Lines.Where(l => l.Event == ReceiptEvent.BlockGained && l.Moment < ReceiptMoment.EnemyActions)
                    .Sum(l => l.BlockChange),
                way.Aftermath.Overkill
            );
        }
    }
}
