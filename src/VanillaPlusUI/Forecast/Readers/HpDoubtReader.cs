using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.ValueProps;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Forecast.Cards;
using VanillaPlusUI.Forecast.Fights;

namespace VanillaPlusUI.Forecast.Readers;

/// <summary>
///     Marks whoever takes a hit that another mod changes by the HP of a player or a pet, once the round
///     has changed that HP.
/// </summary>
/// <remarks>
///     The damage modifiers run on the game's own players and pets, which still have the HP from the start
///     of the round. An enemy comes to them as a copy. A player can't, because a modifier tells a copy from
///     its owner. A card that changes HP has no preview when a modifier reads any.
/// </remarks>
internal sealed class HpDoubtReader : IReactiveReader
{
    private static readonly string[] stages =
    [
        nameof(AbstractModel.ModifyDamageAdditive), nameof(AbstractModel.ModifyDamageMultiplicative),
        nameof(AbstractModel.ModifyDamageMultiplicativeLate), nameof(AbstractModel.ModifyDamageCap),
    ];

    private readonly FightCode code;
    private readonly IReadOnlyList<(AbstractModel Model, MethodInfo Stage)> asked;
    private readonly CreatureMap map;
    private readonly Ledger start;

    /// <summary>
    ///     Creates a reader for a round that begins from <paramref name="start"/>.
    /// </summary>
    public HpDoubtReader(LedgerListeners listeners, CreatureMap map, FightCode code, Ledger start)
    {
        this.map = map;
        this.code = code;
        this.start = start;
        asked = listeners
            .HpReaders.Where(l => !LedgerListeners.IsFromGame(l))
            .SelectMany(l => ModelCode.StagesOf(l.GetType()).Where(s => stages.Contains(s.Name)).Select(s => (l, s)))
            .ToList();
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> React(LedgerEvent change, RoundStep step, Ledger ledger)
    {
        if (asked.Count == 0 || step == RoundStep.CardPlay || change is not HitLanded hit)
            return [];

        CreatureState target = ledger[hit.Creature];
        Ledger before = ledger.With(target with { Hp = target.Hp + hit.HpLost });
        Ledger stale = before
            .Creatures.Where(c => c.Side == Side.Player && start.Contains(c.Id))
            .Aggregate(before, (all, c) => all.With(c with { Hp = start[c.Id].Hp, MaxHp = start[c.Id].MaxHp }));
        return stale.Equals(before)
            ? []
            : asked
                .Where(a => !AnswersTheSame(a.Model, a.Stage, hit, step, before, stale))
                .SelectMany(a => PatchReader
                    .ReachedBy(hit, ledger)
                    .Select(c => new LeaveOut(c, a.Model.Id.ToString()))
                );
    }

    private bool AnswersTheSame(
        AbstractModel model,
        MethodInfo stage,
        HitLanded hit,
        RoundStep step,
        Ledger before,
        Ledger stale
    )
    {
        object?[] given = stage
            .GetParameters()
            .Select(p => p.Name switch
                {
                    "target" => map[hit.Creature],
                    "dealer" => hit.Dealer is
                        { } dealer
                        ? map[dealer]
                        : null,
                    "props" => (int)GameDamageStages.Props(hit.Flags),
                    "cardSource" or "cardPlay" => null,
                    _ => ModelCode.Given,
                }
            )
            .ToArray();
        object? now = code.Ask(model, stage.Name, given, step, before);
        return now is not null && now != CodeTracer.Unknown && now.Equals(code.Ask(model, stage.Name, given, step, stale));
    }
}
