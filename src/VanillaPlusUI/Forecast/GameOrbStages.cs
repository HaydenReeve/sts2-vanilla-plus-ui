using System;
using System.Collections.Generic;
using System.Linq;

using HarmonyLib;

using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Orbs;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Orbs;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast;

/// <summary>
///     Answers what orbs ask through the game's own dispatchers, or from the code of whatever answers
///     them, as the forecast has the fight.
/// </summary>
/// <remarks>
///     An orb that the round channels is a detached one with an owner. It never joins the live queue.
/// </remarks>
internal sealed class GameOrbStages : IOrbStages
{
    private static readonly AccessTools.FieldRef<DarkOrb, decimal> darkCharge
        = AccessTools.FieldRefAccess<DarkOrb, decimal>("_evokeVal");

    private static readonly AccessTools.FieldRef<GlassOrb, decimal> glassDamage
        = AccessTools.FieldRefAccess<GlassOrb, decimal>("_passiveVal");

    private readonly string? card;
    private readonly FightCode code;
    private readonly LedgerListeners listeners;
    private readonly Dictionary<(CreatureId, Type), List<OrbModel>> made = new();
    private readonly CreatureMap map;
    private readonly ReactionReader reactions;

    /// <summary>
    ///     Creates the stages for one forecast. <paramref name="card"/> names the card being previewed, if
    ///     there is one.
    /// </summary>
    public GameOrbStages(
        string? card,
        CreatureMap map,
        LedgerListeners listeners,
        FightCode code,
        ReactionReader reactions
    )
    {
        this.card = card;
        this.map = map;
        this.listeners = listeners;
        this.code = code;
        this.reactions = reactions;
    }

    /// <summary>
    ///     Reads the orbs that <paramref name="player"/> holds, or returns <see langword="null"/> outside
    ///     a combat.
    /// </summary>
    public static OrbRow? RowOf(Player? player)
    {
        return player?.PlayerCombatState?.OrbQueue is
            { } queue
            ? new OrbRow([.. queue.Orbs.Select(Of)], queue.Capacity, player.Character.BaseOrbSlotCount == 0)
            : null;
    }

    /// <summary>
    ///     Reads one orb. The game's orbs don't declare variables, and their values come with Focus
    ///     on top, which hides what they started from, so the starts are written here.
    /// </summary>
    private static Orb Of(OrbModel orb)
    {
        (OrbKind kind, decimal passive, decimal evoke) = orb switch
        {
            LightningOrb => (OrbKind.HitRandom, 3m, 8m),
            FrostOrb => (OrbKind.Block, 2m, 5m),
            GlassOrb glass => (OrbKind.HitAll, glassDamage(glass), 0m),
            DarkOrb dark => (OrbKind.HitWeakest, 6m, darkCharge(dark)),
            PlasmaOrb => (OrbKind.None, 0m, 0m),
            _ => (OrbKind.Unknown, 0m, 0m),
        };
        return new Orb(orb.Id.ToString(), kind, passive, evoke, orb);
    }

    /// <inheritdoc/>
    public decimal ModifyValue(Orb orb, decimal amount, Ledger ledger)
    {
        return Hook.ModifyOrbValue(listeners.For(ledger).Combat, (OrbModel)orb.Model, amount);
    }

    /// <inheritdoc/>
    public int? TriggersOf(Orb orb, RoundStep step, Ledger ledger)
    {
        const string HOOK = nameof(AbstractModel.ModifyOrbPassiveTriggerCounts);
        OrbModel model = (OrbModel)orb.Model;
        int count = 1;

        foreach ((AbstractModel listener, _) in reactions.OnOrbs(HOOK, ledger))
        {
            // The game's own only read, but they look at the live queue.
            if (LedgerListeners.IsFromGame(listener) && IsLive(model.Owner, ledger))
                count = listener.ModifyOrbPassiveTriggerCounts(model, count);
            else if (code.Ask(listener, HOOK, [model, count], step, ledger) is int answer)
                count = answer;
            else
                return null;
        }

        return count;
    }

    /// <inheritdoc/>
    public Orb? Make(CreatureId owner, object kind, OrbRow row)
    {
        Type type = (Type)kind;
        Player player = map[owner].Player!;
        if (!made.TryGetValue((owner, type), out List<OrbModel>? spare))
            made[(owner, type)] = spare = [];

        OrbModel? free = spare.Find(o => row.Find(o) is null);

        if (free is null)
        {
            free = ModelDb.GetById<OrbModel>(ModelDb.GetId(type)).ToMutable();
            free.Owner = player;
            spare.Add(free);
        }

        Orb orb = Of(free);
        return orb.Kind == OrbKind.Unknown || PatchReader.ChangesOrb(player.Creature, type) ? null : orb;
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> AfterChannelled(CreatureId owner, Orb orb, RoundStep step, Ledger ledger)
    {
        return Answers(
            nameof(AbstractModel.AfterOrbChanneled),
            step,
            ledger,
            new Dictionary<string, object?> { ["player"] = map[owner].Player, ["orb"] = orb.Model }
        );
    }

    /// <inheritdoc/>
    public IEnumerable<ForecastEffect> AfterEvoked(
        Orb orb,
        IReadOnlyList<CreatureId> targets,
        RoundStep step,
        Ledger ledger
    )
    {
        return Answers(
            nameof(AbstractModel.AfterOrbEvoked),
            step,
            ledger,
            new Dictionary<string, object?>
            {
                ["orb"] = orb.Model, ["targets"] = targets.Select(t => map[t]).ToArray<object?>(),
            }
        );
    }

    /// <inheritdoc/>
    public IReadOnlyList<ForecastEffect> Unread(object cause, RoundStep step, Ledger ledger)
    {
        string source = cause switch
        {
            Orb orb => orb.Source,
            Type type => ModelDb.GetId(type).ToString(),
            _ => cause.GetType().Name,
        };
        if (step != RoundStep.CardPlay)
            return ledger.Creatures.Select(c => new LeaveOut(c.Id, source)).ToList();

        ForecastLog.Stops($"what {source} does");
        return [new NotPreviewed(card!)];
    }

    private IEnumerable<ForecastEffect> Answers(
        string hook,
        RoundStep step,
        Ledger ledger,
        IReadOnlyDictionary<string, object?> arguments
    )
    {
        return reactions.Answers(reactions.OnOrbs(hook, ledger), hook, null, step, arguments);
    }

    /// <summary>
    ///     Whether <paramref name="player"/> still holds the orbs that they do in the live fight.
    /// </summary>
    private static bool IsLive(Player player, Ledger ledger)
    {
        OrbQueue queue = player.PlayerCombatState!.OrbQueue;
        return ledger[CreatureMap.IdOf(player.Creature)].Orbs!.Orbs.Select(o => o.Model).SequenceEqual(queue.Orbs);
    }
}
