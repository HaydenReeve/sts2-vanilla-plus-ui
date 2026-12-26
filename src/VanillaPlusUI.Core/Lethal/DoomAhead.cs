using System;
using System.Collections.Generic;
using System.Linq;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.Core.Lethal;

/// <summary>
///     How far a creature that lives through the round is from dying to Doom.
/// </summary>
/// <param name="Damage">
///     How much more damage would have Doom kill it this round, or <see langword="null"/> when Doom
///     doesn't come due. Where chance decides, it is the most for an enemy. For a player, it is the
///     least.
/// </param>
/// <param name="DamageInDoubt">Whether it may take another amount.</param>
/// <param name="IsDueNext">
///     Whether the creature ends the forecast low on HP. It is so low that Doom kills it the next
///     time.
/// </param>
/// <param name="NextInDoubt">Whether it may end on more.</param>
public sealed record DoomAhead(int? Damage, bool DamageInDoubt, bool IsDueNext, bool NextInDoubt)
{
    /// <summary>
    ///     Reads what <paramref name="result"/> says about the Doom of the creature with
    ///     <paramref name="id"/>, whose power is <paramref name="doom"/>. Everything is in doubt when the
    ///     forecast leaves something out for the creature.
    /// </summary>
    public static DoomAhead Of(ForecastResult result, CreatureId id, string doom)
    {
        CreatureForecast forecast = result.For(id);
        bool inDoubt = forecast.NotPreviewed.Count > 0;

        List<int?> gaps = result.Receipts.TryGetValue(id, out Receipt? receipt)
            ? receipt.Ways.Keys.Select(w => Gap(receipt.Block, w.Lines, doom)).Distinct().ToList()
            : [];
        bool isEnemy = result.Outcomes[0].Ledger[id].Side == Side.Enemy;
        int? damage = isEnemy ? gaps.Max() : gaps.Min();

        List<CreatureState> ends = result.Outcomes.Select(o => o.Ledger[id]).ToList();
        bool isDue = forecast.WorstHp > 0 && ends.Exists(IsDoomed);
        return new DoomAhead(damage, inDoubt || gaps.Count > 1, isDue, inDoubt || !ends.TrueForAll(IsDoomed));

        bool IsDoomed(CreatureState state)
        {
            return state.IsAlive && LethalCountdown.DoomKills(state.Hp, state.PowerAmount(doom));
        }
    }

    /// <summary>
    ///     Returns the damage that <paramref name="lines"/> leave to do before <paramref name="doom"/>
    ///     comes due, or <see langword="null"/> when it doesn't or when the creature is dead by then.
    ///     Damage now first has to use up what no line uses of the block that the creature starts with.
    /// </summary>
    private static int? Gap(int block, IEnumerable<ReceiptLine> lines, string doom)
    {
        int unused = block;
        bool isCleared = false;

        foreach (ReceiptLine line in lines)
        {
            if (line.Event == ReceiptEvent.Spared && line.Source == doom)
                return (line.HpAfter - line.Amount) + unused;

            isCleared |= line.Event == ReceiptEvent.BlockCleared;
            if (!isCleared)
                unused = Math.Min(unused, line.BlockAfter);
        }

        return null;
    }
}
