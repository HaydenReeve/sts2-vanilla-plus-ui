using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;

namespace VanillaPlusUI.GameCode.Tests;

/// <summary>
///     Writes down one creature's HP and block each time the game changes either, and compares them
///     with its receipt.
/// </summary>
internal sealed class RealRound : IDisposable
{
    private readonly ICombatState combat;
    private readonly Creature creature;
    private readonly CreatureForecast forecast;
    private readonly bool isWhole;
    private readonly Receipt receipt;
    private readonly List<State> states;
    private bool isNextTurn;

    /// <summary>
    ///     Starts to follow <paramref name="creature"/>, whose <paramref name="forecast"/> has the
    ///     <paramref name="receipt"/>.
    /// </summary>
    public RealRound(ICombatState combat, Creature creature, CreatureForecast forecast, Receipt receipt)
    {
        this.combat = combat;
        this.creature = creature;
        this.forecast = forecast;
        this.receipt = receipt;
        isWhole = receipt.Possible.Count == 0 && receipt.Lines.All(l => l.Certain);
        states = [Now()];
        creature.CurrentHpChanged += Note;
        creature.BlockChanged += Note;
        CombatManager.Instance.TurnEnded += StartNextTurn;
    }

    public void Dispose()
    {
        creature.CurrentHpChanged -= Note;
        creature.BlockChanged -= Note;
        CombatManager.Instance.TurnEnded -= StartNextTurn;
    }

    /// <summary>
    ///     Returns where the receipt says something else than the game did. A certain receipt has to match
    ///     change by change, up to a death. Any other has to match wherever it says a moment ends on
    ///     certain HP or block. <paramref name="isCut"/> says that the game stopped partway.
    /// </summary>
    public IEnumerable<string> Differences(bool isCut)
    {
        int loss = receipt.Lines.Sum(l => l.Overkill - l.HpChange);
        if (loss != forecast.Likeliest.Loss)
            yield return Wrong($"costs {loss} where the bar shows {forecast.Likeliest.Loss}");

        if ((isWhole ? Step(isCut) : Ends(isCut)) is
            { } difference)
            yield return Wrong(difference);
    }

    private string? Step(bool isCut)
    {
        int at = 0;

        foreach (ReceiptLine line in receipt.Lines)
        {
            State after = new(line.Moment, line.HpAfter, line.BlockAfter);
            State before = states[at];
            if (before.Hp == 0 && after.Hp == 0)
                continue;

            // A hit changes the block, then the HP.
            int most = at + (2 * line.Times);

            while (!states[at].Has(after))
            {
                if (at == states.Count - 1)
                    return isCut ? null : $"has {Text(line)}, and the game stops at {states[at]}";

                at++;
                if (at > most || !states[at].IsBetween(before, after) || states[at].Moment != Phase(line.Moment))
                    return $"has {Text(line)}, and the game goes to {states[at]} in {states[at].Moment}";
            }
        }

        // The forecast leaves a dead Osty dead, and the game brings it back.
        return at == states.Count - 1 || states[at].Hp == 0 ? null : $"ends, and the game goes on to {states[at + 1]}";
    }

    private string? Ends(bool isCut)
    {
        foreach (ReceiptLine line in receipt.Lines)
        {
            ReceiptMoment phase = Phase(line.Moment);
            bool isLast = receipt.Lines.Last(l => Phase(l.Moment) == phase) == line
                && !receipt.Possible.Any(l => Phase(l.Moment) == phase && l.Moment > line.Moment);
            if (!isLast || line.HpAfter == 0)
                continue;

            // Where the game stopped, the rest of the moment never came.
            State real = states.Last(s => s.Moment <= phase);
            if (isCut && states[^1].Moment <= phase)
                return null;

            if ((line.HpCertain && real.Hp != line.HpAfter) || (line.BlockCertain && real.Block != line.BlockAfter))
                return $"is certain that {phase} ends after {Text(line)}, and the game has {real}";
        }

        return null;
    }

    private string Wrong(string difference)
    {
        return $"the receipt of {creature.ModelId} {difference}. "
            + $"It reads {string.Join("; ", receipt.Lines.Select(Text))}. "
            + $"The game went {string.Join(", ", states)}";
    }

    /// <summary>
    ///     Returns the moment that <see cref="State.Moment"/> has for <paramref name="moment"/>. Nothing
    ///     in the game says when the enemies' last move is over.
    /// </summary>
    private static ReceiptMoment Phase(ReceiptMoment moment)
    {
        return moment == ReceiptMoment.EnemyActions ? ReceiptMoment.EnemyTurnEnd : moment;
    }

    private void StartNextTurn(CombatState _)
    {
        isNextTurn |= combat.CurrentSide == CombatSide.Player;
    }

    private void Note(int _, int __)
    {
        // What the game gives back once it has won the fight is no part of the round.
        if (CombatManager.Instance.IsInProgress)
            states.Add(Now());
    }

    private State Now()
    {
        ReceiptMoment moment = combat.CurrentSide == CombatSide.Enemy
            ?
            CombatManager.Instance.IsEnemyTurnStarted ? ReceiptMoment.EnemyTurnEnd : ReceiptMoment.EnemyTurnStart
            : isNextTurn
                ? ReceiptMoment.PlayerTurnStart
                : ReceiptMoment.PlayerTurnEnd;
        return new State(moment, creature.CurrentHp, creature.Block);
    }

    internal static string Text(ReceiptLine line)
    {
        string modifiers = string.Concat(line.Modifiers.Select(m => $" {m.Share:+0;-0} {m.Source}"));
        string saved = string.Concat(line.HpModifiers.Select(m => $" ({m.Share:+0;-0} {m.Source})"));
        string times = line.Times > 1 ? $" x{line.Times}" : "";
        string overkill = line.Overkill > 0 ? $", {line.Overkill} past the death" : "";
        return
            $"{line.Event} {line.Source} {line.Amount}{modifiers}{times}{saved} = {line.HpAfter}/{line.BlockAfter}{overkill}";
    }

    private sealed record State(ReceiptMoment Moment, int Hp, int Block)
    {
        /// <summary>
        ///     Whether both are the same HP and block. Nothing reads the block of the dead.
        /// </summary>
        public bool Has(State other)
        {
            return Hp == other.Hp && (Block == other.Block || Hp == 0);
        }

        /// <summary>
        ///     Whether the game can pass through this on the way from one to the other.
        /// </summary>
        public bool IsBetween(State before, State after)
        {
            return Hp >= Math.Min(before.Hp, after.Hp)
                && Hp <= Math.Max(before.Hp, after.Hp)
                && (after.Hp == 0
                    || (Block >= Math.Min(before.Block, after.Block) && Block <= Math.Max(before.Block, after.Block)));
        }

        public override string ToString()
        {
            return $"{Hp}/{Block}";
        }
    }
}
