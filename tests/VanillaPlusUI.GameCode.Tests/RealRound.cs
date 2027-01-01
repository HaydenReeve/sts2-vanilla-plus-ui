using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;

using VanillaPlusUI.Core.Odds;
using VanillaPlusUI.Core.Receipts;
using VanillaPlusUI.Forecast;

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
    private readonly Receipt receipt;
    private readonly List<State> states;
    private readonly IReadOnlyList<Trail> ways;
    private ForecastEnd? end;

    /// <summary>
    ///     Starts to follow <paramref name="creature"/>, whose <paramref name="forecast"/> has the
    ///     <paramref name="receipt"/>. <paramref name="ways"/> are all the ways its round can go.
    /// </summary>
    public RealRound(
        ICombatState combat,
        Creature creature,
        CreatureForecast forecast,
        Receipt receipt,
        IReadOnlyList<Trail> ways
    )
    {
        this.combat = combat;
        this.creature = creature;
        this.forecast = forecast;
        this.receipt = receipt;
        this.ways = ways;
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
    ///     Returns where the receipt says something else than the bar, or than the game did. The receipt
    ///     has to match the game change by change, up to a death. Where chance decides, one of the ways
    ///     has to, and the receipt of the worst can cost more past a death than the bar shows.
    ///     <paramref name="isCut"/> says that the game stopped partway.
    /// </summary>
    public IEnumerable<string> Differences(bool isCut)
    {
        isCut |= EndWithCosts();
        int loss = receipt.Lines.Sum(l => l.Overkill - l.HpChange);
        HpOutcome worst = forecast.Outcomes.MinBy(o => o.Hp)!;
        if (loss < worst.Loss || (loss > worst.Loss && (ways.Count == 1 || !worst.Dies)))
            yield return Wrong($"costs {loss} where the bar shows {worst.Loss}");

        List<string?> differences = ways.Count == 1
            ? [Step(receipt.Lines, isCut)]
            : ways.Select(w => Step(w.Lines, isCut)).ToList();
        if (differences.TrueForAll(d => d is not null))
            yield return Wrong(differences[0]!);
    }

    /// <summary>
    ///     Keeps what the game did in the players' next turn until the last hit that the forecast counts,
    ///     and returns whether it stopped before that.
    /// </summary>
    private bool EndWithCosts()
    {
        bool knows = end?.Knows(creature) != false;
        int last = states.FindLastIndex(s =>
            s.Moment != ReceiptMoment.PlayerTurnStart || (knows && s.Hp == end![creature].Hp)
        );
        states.RemoveRange(last + 1, states.Count - last - 1);
        return !knows;
    }

    private string? Step(IEnumerable<ReceiptLine> lines, bool isCut)
    {
        int at = 0;

        foreach (ReceiptLine line in lines)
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

        // Something can still take the block of a creature that lies dead until it comes back.
        int next = states.FindIndex(at, s => s != states[at] && (s.Hp > 0 || states[at].Hp > 0));
        return next < 0 ? null : $"ends, and the game goes on to {states[next]}";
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
        if (combat.CurrentSide == CombatSide.Player)
            end ??= new ForecastEnd(combat, true);
    }

    /// <summary>
    ///     Notes a change. Of the players' next turn, only the HP that <see cref="PlayerTurns.Costs"/>
    ///     take is part of the round, and nothing is that the game gives back once it has won the fight.
    /// </summary>
    private void Note(int _, int __)
    {
        if (!CombatManager.Instance.IsInProgress)
            return;

        if (end is null)
            states.Add(Now());
        else if (creature.CurrentHp != states[^1].Hp && PlayerTurns.Costs.Any(c => end[creature].PowerAmount(c) > 0))
            states.Add(new State(ReceiptMoment.PlayerTurnStart, creature.CurrentHp, end[creature].Block));
    }

    private State Now()
    {
        ReceiptMoment moment = combat.CurrentSide == CombatSide.Enemy
            ? CombatManager.Instance.IsEnemyTurnStarted ? ReceiptMoment.EnemyTurnEnd : ReceiptMoment.EnemyTurnStart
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
