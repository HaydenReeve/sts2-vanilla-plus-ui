using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace VanillaPlusUI.Core.Code;

/// <summary>
///     Reads the code of a method and of what it calls, without running any of it.
/// </summary>
public static class CodeSearch
{
    /// <summary>
    ///     Whether <paramref name="isMatch"/> holds for the code of <paramref name="start"/>, or of any
    ///     method that <paramref name="into"/> leads to from a call in it. It takes a call for reached
    ///     wherever it stands. Code that can't be read counts as a match, and so does a search that passes
    ///     <paramref name="most"/> methods.
    /// </summary>
    public static bool Reaches(
        MethodBase start,
        int most,
        Func<MethodBase, IReadOnlyList<Instruction>, bool> isMatch,
        Func<MethodBase, IEnumerable<MethodBase>> into
    )
    {
        HashSet<MethodBase> found = [start];
        Queue<MethodBase> unread = new(found);

        while (unread.TryDequeue(out MethodBase? method))
        {
            IReadOnlyList<Instruction> code;

            try
            {
                code = Instruction.Read(Instruction.BodyOf(method));
            }
            catch (Exception)
            {
                // A mod built for another version of the game can name members this one lacks.
                return true;
            }

            if (isMatch(method, code))
                return true;

            foreach (MethodBase next in CallsIn(code)
                         .SelectMany(into)
                         .Where(found.Add))
                unread.Enqueue(next);

            if (found.Count > most)
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Returns the methods that <paramref name="code"/> names. Instead of a call through reflection or
    ///     a delegate, it returns the methods in the static fields that the code reads, which are what it
    ///     can run. That call stays when there are none. A handler that the code only takes off an event
    ///     isn't run there, so it is left out.
    /// </summary>
    public static IEnumerable<MethodBase> CallsIn(IReadOnlyList<Instruction> code)
    {
        IReadOnlyList<MethodBase>? named = null;
        return code
            .Where((_, at) => !IsTakenOff(code, at))
            .Select(i => i.Operand)
            .OfType<MethodBase>()
            .SelectMany(m => (IsReflection(m) || RunsDelegate(m)) && (named ??= NamedIn(code)).Count > 0
                ? named
                : [m]
            );
    }

    /// <summary>
    ///     Whether <paramref name="method"/> runs another that only the live objects can name.
    /// </summary>
    public static bool IsReflection(MethodBase method)
    {
        return method.Name == nameof(MethodBase.Invoke) && method.DeclaringType?.IsAssignableTo(typeof(MethodBase)) == true;
    }

    /// <summary>
    ///     Whether <paramref name="method"/> runs whatever a delegate names.
    /// </summary>
    public static bool RunsDelegate(MethodBase method)
    {
        return method.Name is nameof(Action.Invoke) or nameof(Delegate.DynamicInvoke)
            && method.DeclaringType?.IsAssignableTo(typeof(Delegate)) == true;
    }

    /// <summary>
    ///     Whether the instruction at <paramref name="at"/> names a handler for an event to let go of, when it
    ///     is a method of the object itself. The compiler makes a delegate of it first.
    /// </summary>
    private static bool IsTakenOff(IReadOnlyList<Instruction> code, int at)
    {
        return code[at].Op == OpCodes.Ldftn
            && at + 2 < code.Count
            && code[at + 2].Operand is MethodBase
            {
                IsSpecialName: true,
            } accessor
            && accessor.Name.StartsWith("remove_", StringComparison.Ordinal);
    }

    private static List<MethodBase> NamedIn(IReadOnlyList<Instruction> code)
    {
        List<MethodBase> named = [];

        foreach (FieldInfo field in code.Where(i => i.Op == OpCodes.Ldsfld).Select(i => (FieldInfo)i.Operand!))
        {
            // The compiler keeps the lambdas that the code makes in fields too, and the code names those.
            if (field.FieldType.IsAssignableTo(typeof(Delegate)) && !field.Name.StartsWith('<'))
            {
                named.AddRange((StaticFields.Read(field) as Delegate)?.GetInvocationList().Select(d => d.Method) ?? []);
                continue;
            }

            bool isOne = field.FieldType.IsAssignableTo(typeof(MethodBase));
            if (!isOne && !field.FieldType.IsAssignableTo(typeof(IEnumerable<MethodBase>)))
                continue;

            object? held = StaticFields.Read(field);
            IEnumerable<MethodBase?> all = held as IEnumerable<MethodBase?> ?? [held as MethodBase];
            // One that isn't there leaves the call without a name.
            if (all.Any(m => m is null))
                return [];

            named.AddRange(all.OfType<MethodBase>());
        }

        return named;
    }
}
