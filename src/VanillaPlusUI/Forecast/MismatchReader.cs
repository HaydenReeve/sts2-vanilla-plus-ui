using System;
using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Reports;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Builds a <see cref="MismatchReport"/> from the live fight. It only reads the game.
/// </summary>
internal sealed class MismatchReader
{
    private readonly IReadOnlyList<(Creature Creature, ReportedCreature Before)> creatures;
    private readonly int noted;

    /// <summary>
    ///     The version of this mod, from its manifest.
    /// </summary>
    public static string? ModVersion => ModManager.Mods
        .FirstOrDefault(m => m.assemblies.Contains(typeof(MismatchReader).Assembly))
        ?.manifest?.version;

    /// <summary>
    ///     Notes how <paramref name="creatures"/> are as the players' turn ends.
    /// </summary>
    public MismatchReader(IEnumerable<Creature> creatures)
    {
        this.creatures = creatures.Select(c => (c, AsTurnEnds(c))).ToList();
        noted = CombatManager.Instance.History.Entries.Count();
    }

    /// <summary>
    ///     Returns the report of <paramref name="round"/>, which left everyone as <paramref name="end"/>
    ///     says. <paramref name="fits"/> returns whether an outcome fits a creature, or
    ///     <see langword="null"/> when the creature wasn't compared.
    /// </summary>
    public MismatchReport Read(
        ForecastLog.PendingForecast round,
        ForecastEnd end,
        MismatchVerdict verdict,
        Func<Creature, bool?> fits
    )
    {
        IEnumerable<ReportedCreature> known = creatures.Select(c => c.Before.With(round.Forecast) with
            {
                After = ReportedState.Of(end[c.Creature]), Fits = fits(c.Creature),
            }
        );
        IEnumerable<ReportedCreature> joined = end
            .Creatures.Except(round.Creatures)
            .Select(c => Named(c, ReportedState.Of(end[c])));
        return new MismatchReport
        {
            ModVersion = ModVersion,
            GameVersion = ModHelper.GetGameVersion(),
            Verdict = verdict,
            Truncated = round.Forecast.Truncated,
            FightEnded = !CombatManager.Instance.IsInProgress,
            Round = round.Number,
            PlayerCount = round.Combat.Players.Count,
            IsMultiplayer = RunManager.Instance.NetService.Type != NetGameType.Singleplayer,
            EncounterId = round.Combat.Encounter?.Id.ToString(),
            // A mod without an ID has only a path, which can hold a player's name.
            GameplayMods
                = GameplayMods
                    .Changing.Where(m => m.manifest?.id is not null)
                    .Select(m => new ReportedMod(m.manifest!.id!, m.manifest.version))
                    .ToList(),
            Creatures = [.. known, .. joined],
            History = CombatManager.Instance.History.Entries.Skip(noted).Select(Event).OfType<ReportedEvent>().ToList(),
        };
    }

    private static ReportedCreature AsTurnEnds(Creature creature)
    {
        ReportedState now = StateOf(creature);
        return Named(creature, now) with
        {
            Before = now,
            Relics = ReportedCreature.OrNothing(creature.Player?.Relics.Select(r => r.Id.ToString())),
            Move = creature.Monster?.NextMove?.Id,
            Planned = ReportedCreature.OrNothing(IntentReader.Planned(creature).Select(Intent)),
            Shown = ReportedCreature.OrNothing(IntentReader.Shown(creature).Select(Intent)),
        };
    }

    private static ReportedCreature Named(Creature creature, ReportedState now)
    {
        return new ReportedCreature(
            creature.ModelId.ToString(),
            CreatureMap.IdOf(creature).Value,
            creature.Side == CombatSide.Enemy ? Side.Enemy : Side.Player
        ) { Owner = SlotOf(creature.PetOwner?.Creature), After = now };
    }

    private static ReportedState StateOf(Creature creature)
    {
        return ReportedState.Of(LedgerReader.StateOf(creature));
    }

    private static int? SlotOf(Creature? creature)
    {
        return CreatureMap.TryIdOf(creature)?.Value;
    }

    private static ReportedIntent Intent(AbstractIntent? intent)
    {
        string kind = intent?.GetType().Name ?? "None";
        return intent is AttackIntent attack
            ? new ReportedIntent(kind, attack.DamageCalc?.Invoke(), attack.Repeats)
            : new ReportedIntent(kind);
    }

    /// <summary>
    ///     Returns <paramref name="entry"/> as a <see cref="ReportedEvent"/>, or <see langword="null"/>
    ///     when a report doesn't keep that kind of entry.
    /// </summary>
    private static ReportedEvent? Event(CombatHistoryEntry entry)
    {
        ReportedEvent named = new(
            entry.GetType().Name.Replace("Entry", "", StringComparison.Ordinal),
            SlotOf(entry.Actor)
        );
        return entry switch
        {
            DamageReceivedEntry hit => named with
            {
                By = SlotOf(hit.Dealer),
                Model = hit.CardSource?.Id.ToString(),
                Amount = hit.Result.UnblockedDamage,
                Blocked = hit.Result.BlockedDamage,
            },
            BlockGainedEntry block => named with { Model = block.CardPlay?.Card.Id.ToString(), Amount = block.Amount },
            PowerReceivedEntry power => named with
            {
                By = SlotOf(power.Applier), Model = power.Power.Id.ToString(), Amount = power.Amount,
            },
            MonsterPerformedMoveEntry move => named with { Model = move.Move.Id },
            CardPlayFinishedEntry card => named with { Model = card.CardPlay.Card.Id.ToString() },
            SummonedEntry summon => named with { Amount = summon.Amount },
            _ => null,
        };
    }
}
