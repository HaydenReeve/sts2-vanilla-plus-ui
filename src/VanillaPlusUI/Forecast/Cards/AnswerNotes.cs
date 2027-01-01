using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;
using VanillaPlusUI.Forecast.Fights;
using VanillaPlusUI.Forecast.Readers;

namespace VanillaPlusUI.Forecast.Cards;

/// <summary>
///     What the models of other mods may write down while an orb, or an answer to a card's powers, changes
///     the fight. A rule of the run listens to every hit, but most of what it holds, such as what it is
///     set up to do, stays as it is.
/// </summary>
internal sealed class AnswerNotes
{
    /// <summary>
    ///     Stands for notes that the background thread is still to find.
    /// </summary>
    private static readonly Trace coming = Trace.Empty with { };

    private static readonly string[] deaths = [nameof(AbstractModel.AfterDeath)];

    /// <summary>
    ///     The models that do nothing but write to <see cref="Written"/>.
    /// </summary>
    private readonly List<AbstractModel> known = [];

    private readonly List<AbstractModel> unknown = [];

    /// <summary>
    ///     The models that do nothing as a creature dies but write something down.
    /// </summary>
    private readonly HashSet<AbstractModel> idleAtDeath = new(ReferenceEqualityComparer.Instance);

    private AnswerNotes(ICombatState combat)
    {
        IEnumerable<AbstractModel> listeners = combat.RunState.IterateHookListeners(combat);

        foreach (AbstractModel listener in listeners.Where(l => !LedgerListeners.IsFromGame(l)))
        {
            Trace? notes = ModelCode.NotesIn(ReactionReader.AnswerHooks, listener, combat, coming);
            Trace? atDeath = ModelCode.NotesIn(deaths, listener, combat, coming);
            AreComing |= ReferenceEquals(notes, coming) || ReferenceEquals(atDeath, coming);
            if (atDeath is not null)
                idleAtDeath.Add(listener);

            (notes is null ? unknown : known).Add(listener);
            Written = Written.Or(notes ?? coming);
        }
    }

    /// <summary>
    ///     Whether the background thread is still to find some notes, so that these can't be used.
    /// </summary>
    public bool AreComing { get; }

    /// <summary>
    ///     Each field that the models write to and do nothing more, as unknown.
    /// </summary>
    public Trace Written { get; } = Trace.Empty;

    /// <summary>
    ///     Returns the notes in <paramref name="combat"/> as it is now. Call this on the main thread.
    /// </summary>
    public static AnswerNotes In(ICombatState combat)
    {
        return KnownAnswers.Keep(combat, nameof(AnswerNotes), () => new AnswerNotes(combat));
    }

    /// <summary>
    ///     Whether <paramref name="listener"/> surely leaves the fight alone as a creature dies.
    /// </summary>
    public bool IsIdleAtDeath(AbstractModel listener)
    {
        return idleAtDeath.Contains(listener);
    }

    /// <summary>
    ///     Whether <paramref name="listener"/> may do more than write something down as it answers a hit, block,
    ///     or a power.
    /// </summary>
    public bool Acts(AbstractModel listener)
    {
        return unknown.Contains(listener);
    }

    /// <summary>
    ///     Whether <paramref name="field"/> may hold something else once an orb or an answer has changed the
    ///     fight.
    /// </summary>
    public bool MayBeIn(FieldInfo field)
    {
        return Written.Memory.Keys.Any(k => k.Name.Equals(field))
            || (ReactionReader.MayNoteAnAnswer(field) && (unknown.Exists(Has) || !known.Exists(Has)));

        bool Has(AbstractModel model)
        {
            return ModelCode.ModelOf(field)!.IsInstanceOfType(model);
        }
    }
}
