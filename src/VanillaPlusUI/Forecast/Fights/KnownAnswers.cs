using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Models;

using VanillaPlusUI.Core.Code;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Keeps what a mod's rule of the run and its patches were found to do in a fight, from one
///     forecast to the next. Following that code takes far longer than the rest of a forecast, and few
///     cards change anything it looks at. An answer is used only while everything it was read from is
///     still the same.
/// </summary>
/// <remarks>
///     A frame never waits for an answer. The answer is found on a background thread while the game
///     goes on, so the fight can change under it. That does no harm, because the main thread reads
///     everything the answer rests on again before it uses it. Call everything here on the main
///     thread.
/// </remarks>
internal static class KnownAnswers
{
    private static readonly ConditionalWeakTable<ICombatState, Dictionary<object, Known>> fights = new();

    /// <summary>
    ///     What the game has said since the fight last changed. See <see cref="Keep"/>.
    /// </summary>
    private static readonly Dictionary<(ICombatState, object), object?> kept = [];

    private static readonly List<Question> missing = [];

    /// <summary>
    ///     Everything that the game told of what happens in <see cref="told"/> when the first thing was
    ///     <see cref="kept"/>.
    /// </summary>
    private static readonly List<AbstractModel> listeners = [];

    private static ICombatState? told;

    /// <summary>
    ///     Whether <see cref="TryWith"/> has looked at who listens since it began.
    /// </summary>
    private static bool isSure;

    private static bool collects;

    /// <summary>How often the fight has changed.</summary>
    private static int version;

    private static Task<List<(Question, Known)>>? work;

    /// <summary>
    ///     Returns what <paramref name="find"/> answers to <paramref name="question"/> in the fight as it
    ///     is now, or <paramref name="meanwhile"/> inside <see cref="TryWith"/> when nobody knows yet. The
    ///     question has to hold everything the answer depends on, apart from what is noted in the
    ///     <see cref="Reads"/>.
    /// </summary>
    public static T Get<T>(ICombatState combat, object question, T meanwhile, Func<Reads, T> find)
    {
        return TryGet(combat, question, null, out T? known) ? known! : Ask(combat, question, null, meanwhile, find);
    }

    /// <summary>
    ///     Returns what <paramref name="find"/> answers on the same terms as
    ///     <see cref="Get{T}(ICombatState, object, T, Func{Reads, T})"/>, once <paramref name="before"/> has
    ///     written down what it may. The answer for when nothing has does as well, unless it was read from
    ///     a place that <paramref name="before"/> writes to.
    /// </summary>
    public static T GetAfter<T>(
        ICombatState combat,
        Trace before,
        object question,
        T meanwhile,
        Func<Reads, T> find
    )
    {
        return TryGet(combat, (question, Values.Of(Trace.Empty)), null, out T? known, before)
            ? known!
            : Get(combat, (question, Values.Of(before)), meanwhile, find);
    }

    /// <summary>
    ///     Whether <see cref="GetForNow"/> has an answer to <paramref name="question"/> about
    ///     <paramref name="subject"/> already, for one that takes some work to ask for.
    /// </summary>
    public static bool TryGetForNow<T>(ICombatState combat, object question, object subject, out T? answer)
    {
        return TryGet(combat, question, (version, subject), out answer);
    }

    /// <summary>
    ///     Returns what <paramref name="find"/> answers about <paramref name="subject"/>, on the same
    ///     terms as <see cref="Get{T}(ICombatState, object, T, Func{Reads, T})"/>. The answer is only good
    ///     until the fight next changes, because not all that it rests on is noted. Only the last answer
    ///     to <paramref name="question"/> is kept, and none outside <see cref="TryWith"/>.
    /// </summary>
    public static T GetForNow<T>(ICombatState combat, object question, object subject, T meanwhile, Func<Reads, T> find)
    {
        return TryGetForNow(combat, question, subject, out T? known)
            ? known!
            : Ask(combat, question, (version, subject), meanwhile, find);
    }

    /// <summary>
    ///     Returns what <paramref name="ask"/> has the game say about <paramref name="question"/>. Inside
    ///     <see cref="TryWith"/> that is kept until the fight next changes, because every start of a
    ///     forecast asks the same. It isn't kept if it rests on an answer still to come.
    /// </summary>
    public static T Keep<T>(ICombatState combat, object question, Func<T> ask)
    {
        if (!collects)
            return ask();

        if (kept.TryGetValue((combat, question), out object? said))
            return (T)said!;

        int unknown = missing.Count;
        T now = ask();
        if (missing.Count == unknown)
            kept[(combat, question)] = now;

        return now;
    }

    /// <summary>
    ///     Ends the moment when something has joined or left the fight. The game doesn't tell of every such
    ///     change, as when a player throws a potion away, so each start of a forecast asks this first.
    /// </summary>
    public static void MakeSure(ICombatState combat)
    {
        if (!collects || isSure)
            return;

        isSure = true;
        if (combat == told
            && combat.IterateHookListeners().SequenceEqual(listeners, ReferenceEqualityComparer.Instance))
            return;

        EndMoment();
        told = combat;
        listeners.AddRange(combat.IterateHookListeners());
    }

    private static bool TryGet<T>(
        ICombatState combat,
        object question,
        object? moment,
        out T? answer,
        Trace? before = null
    )
    {
        if ((collects || moment is null)
            && fights.GetOrCreateValue(combat).TryGetValue(question, out Known last)
            && Equals(last.Moment, moment)
            && (before is null || !last.Reads.MeetAny(before))
            && last.Reads.Hold())
        {
            answer = (T?)last.Answer;
            return true;
        }

        answer = default(T?);
        return false;
    }

    private static T Ask<T>(ICombatState combat, object question, object? moment, T meanwhile, Func<Reads, T> find)
    {
        Question asked = new(combat, question, r => find(r)) { Moment = moment };

        if (collects)
        {
            missing.Add(asked);
            return meanwhile;
        }

        Known found = asked.Find();
        fights.GetOrCreateValue(combat)[question] = found;
        return (T)found.Answer!;
    }

    /// <summary>
    ///     Notes that the fight has changed, which ends every answer that is only good for now.
    /// </summary>
    public static void EndMoment()
    {
        version++;
        kept.Clear();
        listeners.Clear();
        told = null;
    }

    /// <summary>
    ///     Runs <paramref name="forecast"/> and returns whether it knew every answer it asked for. When it
    ///     didn't, what it worked out is useless, and the background thread starts on the answers.
    /// </summary>
    public static bool TryWith(Action forecast)
    {
        missing.Clear();
        collects = true;
        isSure = false;

        try
        {
            forecast();
        }
        finally
        {
            collects = false;
        }

        if (missing.Count == 0)
            return true;

        List<Question> questions = missing.DistinctBy(q => q.Asked).ToList();
        work = Task.Run(() =>
            {
                List<(Question, Known)> found = [];
                StaticFields.InBackground(() => found = FindAll(questions));
                return found;
            }
        );
        return false;
    }

    /// <summary>
    ///     Whether the background thread is still looking for answers. Once it isn't, they are known.
    /// </summary>
    public static bool AreComing()
    {
        StaticFields.SetUp();
        if (work?.IsCompleted == false)
            return true;

        foreach ((Question question, Known found) in work?.Result ?? [])
            fights.GetOrCreateValue(question.Combat)[question.Asked] = found;

        work = null;
        return false;
    }

    /// <summary>
    ///     Forgets every answer, for when mods have changed the game's code.
    /// </summary>
    public static void Forget()
    {
        fights.Clear();
        kept.Clear();
        work = null;
    }

    private static List<(Question, Known)> FindAll(List<Question> questions)
    {
        List<(Question, Known)> found = [];

        foreach (Question question in questions)
        {
            try
            {
                found.Add((question, question.Find()));
            }
            catch (Exception)
            {
                // The fight changed at the wrong moment, or whoever asks again meets the same error.
            }
        }

        return found;
    }

    private sealed record Question(ICombatState Combat, object Asked, Func<Reads, object?> Answer)
    {
        /// <summary>
        ///     What the answer is only good for, or <see langword="null"/> when it lasts for as long as its
        ///     <see cref="Reads"/> hold.
        /// </summary>
        public object? Moment { get; init; }

        public Known Find()
        {
            Reads reads = new();
            return new Known(reads, Answer(reads), Moment);
        }
    }

    private readonly record struct Known(Reads Reads, object? Answer, object? Moment);

    /// <summary>
    ///     A list of values that is part of a question.
    /// </summary>
    public sealed class Values(object?[] items) : IEquatable<Values>
    {
        private static readonly Values none = new([]);
        private readonly object?[] items = items;

        /// <inheritdoc/>
        public bool Equals(Values? other)
        {
            return other is not null && Reads.AreAllSame(items, other.items);
        }

        /// <summary>
        ///     Returns what <paramref name="before"/> has written, and where.
        /// </summary>
        public static Values Of(Trace before)
        {
            return before.Memory.IsEmpty
                ? none
                : new Values([.. before.Memory.SelectMany(m => new[] { m.Key.Holder, m.Key.Name, m.Value })]);
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj)
        {
            return Equals(obj as Values);
        }

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            return items.Length;
        }
    }
}
