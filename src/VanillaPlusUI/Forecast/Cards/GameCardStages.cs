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
///     Runs the block and the powers one card gives through the game's own modifiers, as the forecast
///     has them.
/// </summary>
/// <remarks>
///     The modifiers never see a card play, as in the game's own card previews, because Stretch writes
///     down that it has given its bonus when it sees one.
/// </remarks>
internal sealed class GameCardStages : ICardStages
{
    private static readonly string artifact = PowerKeys.Of<ArtifactPower>();

    private readonly CardModel card;
    private readonly ICombatState combat;
    private readonly LedgerListeners listeners;
    private readonly CreatureMap map;

    public GameCardStages(CardModel card, ICombatState combat, CreatureMap map, LedgerListeners listeners)
    {
        this.card = card;
        this.combat = combat;
        this.map = map;
        this.listeners = listeners;
    }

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

    public IReadOnlyList<ForecastEffect> ModifyPower(ChangePower change, bool fromCard, Ledger ledger)
    {
        Creature target = map[change.Target];
        PowerModel model = PowerKeys.ModelOf(change.PowerId);
        PowerModel? live = target.GetPower(model.Id);

        // The game scales some of the powers an enemy gains to the size of the party.
        if (live is null
            && model.ShouldScaleInMultiplayer
            && target.Side == CombatSide.Enemy
            && combat.Players.Count > 1)
            return [new NotPreviewed(change.PowerId)];

        PowerModel power = live ?? model.ToMutable();
        ICombatState now = listeners.For(ledger).Combat;
        CardModel? source = fromCard ? card : null;
        decimal given = Hook.ModifyPowerAmountGiven(
            now,
            power,
            card.Owner.Creature,
            change.Delta,
            target,
            source,
            out _
        );
        int amount = (int)Hook.ModifyPowerAmountReceived(
            now,
            power,
            target,
            given,
            card.Owner.Creature,
            out IEnumerable<AbstractModel> modifiers
        );
        List<ForecastEffect> effects = [change with { Delta = amount }];

        // Artifact loses a stack for each debuff it stops, and keeps no other trace of it.
        if (modifiers.OfType<ArtifactPower>().Any())
            effects.Add(new ChangePower(change.Target, artifact, -1));

        // This power gives another one, and takes it back when its owner's turn ends.
        if (amount != 0 && model is ITemporaryPower temporary)
        {
            int passedOn = ModelCode.Adds(model) == true ? amount : -amount;
            ChangePower inner = new(change.Target, PowerKeys.Of(temporary.InternallyAppliedPower), passedOn);
            effects.AddRange(ModifyPower(inner, fromCard, ledger));
        }

        return effects;
    }
}
