using System.Collections.Generic;
using System.Linq;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Damage;
using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Rounds;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     Runs the block and the powers that a card or a creature gives through the game's own modifiers,
///     as the forecast has them.
/// </summary>
/// <remarks>
///     The modifiers never see a card play, as in the game's own card previews, because Stretch writes
///     down that it has given its bonus when it sees one.
/// </remarks>
internal sealed class GameCardStages : ICardStages
{
    private static readonly string artifact = PowerKeys.Of<ArtifactPower>();

    private readonly CardModel? card;
    private readonly ICombatState combat;
    private readonly LedgerListeners listeners;
    private readonly CreatureMap map;

    /// <summary>
    ///     Creates the stages for what comes from <paramref name="card"/>, or from no card.
    /// </summary>
    public GameCardStages(CardModel? card, ICombatState combat, CreatureMap map, LedgerListeners listeners)
    {
        this.card = card;
        this.combat = combat;
        this.map = map;
        this.listeners = listeners;
    }

    /// <inheritdoc/>
    public int ModifyBlock(CreatureId target, decimal amount, DamageFlags flags, Ledger ledger)
    {
        return (int)Hook.ModifyBlock(
            listeners.For(ledger).Combat,
            map[target],
            amount,
            GameDamageStages.Props(flags),
            flags.HasFlag(DamageFlags.Card) ? card : null,
            null,
            out _
        );
    }

    /// <inheritdoc/>
    public IReadOnlyList<ForecastEffect> ModifyPower(ChangePower change, bool fromCard, Ledger ledger)
    {
        Creature target = map[change.Target];
        PowerModel model = PowerKeys.ModelOf(change.PowerId);
        PowerModel? live = target.GetPower(model.Id);

        PowerModel power = live ?? model.ToMutable();
        ICombatState now = listeners.For(ledger).Combat;
        CardModel? source = fromCard ? card : null;
        Creature? giver = change.Applier is
            { } applier
            ? map[applier]
            : null;
        decimal given = giver is null
            ? change.Delta
            : Hook.ModifyPowerAmountGiven(now, power, giver, change.Delta, target, source, out _);
        decimal received = Hook.ModifyPowerAmountReceived(
            now,
            power,
            target,
            given,
            giver,
            out IEnumerable<AbstractModel> modifiers
        );
        // The game scales some of the powers an enemy gains to the size of the party.
        if (live is null
            && model.ShouldScaleInMultiplayer
            && target.Side == CombatSide.Enemy
            && combat.Players.Count > 1)
            received = power.GetScaledAmountForMultiplayer(combat, giver, received, target, source);

        int amount = (int)received;
        List<ForecastEffect> effects = [change with { Delta = amount }];

        // Artifact loses a stack for each debuff it stops, and keeps no other trace of it.
        if (modifiers.OfType<ArtifactPower>().Any())
            effects.Add(new ChangePower(change.Target, artifact, -1));

        // This power gives another one, and takes it back when its owner's turn ends. A new one does so before it
        // takes hold, and one that only grows does so after.
        if (amount != 0 && model is ITemporaryPower temporary)
        {
            int passedOn = ModelCode.Adds(model) == true ? amount : -amount;
            ChangePower inner = change with
            {
                PowerId = PowerKeys.Of(temporary.InternallyAppliedPower), Delta = passedOn,
            };
            bool isNew = ledger[change.Target].PowerAmount(change.PowerId) == 0;
            effects.InsertRange(isNew ? 0 : effects.Count, ModifyPower(inner, fromCard, ledger));
        }

        return effects;
    }
}
