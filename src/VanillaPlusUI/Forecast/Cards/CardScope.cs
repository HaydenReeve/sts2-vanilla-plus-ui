using System.Collections.Generic;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Runs;

using VanillaPlusUI.Core.Cards;
using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Core.Rounds;
using VanillaPlusUI.Core.Turns;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     The readers that go by which card is being played. The round has its own, for the card that is
///     previewed or for none, and so has each card that something plays in the round.
/// </summary>
internal sealed class CardScope
{
    private readonly CardReader? card;

    /// <summary>Reads the code in the fight.</summary>
    public FightCode Code { get; }

    /// <summary>
    ///     Plays out what the code does to orbs.
    /// </summary>
    public OrbEffects Orbs { get; }

    /// <summary>
    ///     Finds what other mods' patches change.
    /// </summary>
    public PatchReader Patches { get; }

    /// <summary>
    ///     Answers hits, block, and powers.
    /// </summary>
    public ReactionReader Reactions { get; }

    /// <summary>
    ///     What answers a change, in order, after the readers that go by no card.
    /// </summary>
    public IReadOnlyList<IReactiveReader> Reactors { get; }

    /// <summary>
    ///     What the card itself does, which is nothing when there is none.
    /// </summary>
    public IReadOnlyList<IEffectReader> Effects => card is null ? [] : [card];

    /// <summary>
    ///     Creates the readers for <paramref name="played"/>, or for no card.
    /// </summary>
    public CardScope(
        IRunState run,
        ICombatState combat,
        CreatureMap map,
        LedgerListeners listeners,
        GameTurnStages stages,
        PlayerTurns turns,
        PlayedCard? played
    )
    {
        string? id = played?.Play.CardId;
        Code = new FightCode(combat, map, listeners, stages, turns)
        {
            InDoubt = (played?.InDoubt ?? Trace.Empty).Memory,
        };
        Reactions = new ReactionReader(id, combat, map, listeners, Code, turns);
        Orbs = new OrbEffects(
            new GameOrbStages(id, map, listeners, Code, Reactions),
            new TurnEffects(stages),
            PowerKeys.Of<HibernatePower>()
        );
        Code.Orbs = Orbs;
        Patches = new PatchReader(combat, map, played);
        Reactors = [Reactions, new DeathReader(id, run, combat, map, Code, Reactions), Patches];
        if (played is not null)
        {
            GameCardStages modifiers = new(played.Card, combat, map, listeners);
            card = new CardReader(played.Play, modifiers, stages.FightContinues, Orbs);
        }
    }
}
