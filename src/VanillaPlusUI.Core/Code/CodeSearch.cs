using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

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

            foreach (MethodBase next in code
                         .Select(i => i.Operand)
                         .OfType<MethodBase>()
                         .SelectMany(into)
                         .Where(found.Add))
                unread.Enqueue(next);

            if (found.Count > most)
                return true;
        }

        return false;
    }
}
