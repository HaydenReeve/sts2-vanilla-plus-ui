using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection.Emit;
using System.Runtime.ExceptionServices;

using Shouldly;

using VanillaPlusUI.Core.Ledgers;
using VanillaPlusUI.Core.Reports;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     What the report of an error says, and what it leaves out.
/// </summary>
public class ErrorReportTests
{
    private const string PRIVATE = @"Players\Alex\save";

    /// <summary>
    ///     The name and the path are in both messages, in a line of the stack, and in the name of a method
    ///     that was made at run time.
    /// </summary>
    [Fact]
    public void NoTextOfAnErrorIsInItsReport()
    {
        DynamicMethod made = new(PRIVATE, null, [typeof(Exception)], typeof(object).Module);
        ILGenerator code = made.GetILGenerator();
        code.Emit(OpCodes.Ldarg_0);
        code.Emit(OpCodes.Throw);
        Exception inner = ExceptionDispatchInfo.SetRemoteStackTrace(
            new KeyNotFoundException(PRIVATE),
            $"at Alex.Save() in {PRIVATE}:line 1"
        );
        Exception error = Catch(() => made.CreateDelegate<Action<Exception>>()(inner));
        error = new InvalidOperationException($"{PRIVATE} failed", error);
        error.ToString().ShouldContain("Alex.Save()");
        error.ToString().ShouldContain("KeyNotFoundException");

        ErrorReport report = Report(error);

        report.Errors.ShouldBe(["System.InvalidOperationException", "System.Collections.Generic.KeyNotFoundException"]);
        report.Stack!.ShouldContain("unknown");
        report.ToJson().ShouldNotContain("Alex");
        report.ToJson().ShouldNotContain("save");
        report.ToJson().ShouldNotContain("Players");
    }

    /// <summary>
    ///     The assembly of the tests stands for another mod.
    /// </summary>
    [Fact]
    public void AMethodOfTheModOrOfDotNetIsNamedAndOneOfAnotherModIsNot()
    {
        ErrorReport report = Report(Catch(() => _ = new Dictionary<Mine, int>()[new Mine()]));
        report.Stack!.ShouldContain(l => l.StartsWith("System.Collections.Generic.Dictionary`2.get_Item+"));
        report.Stack![^1].ShouldBe("mod:VanillaPlusUI.Core.Tests");

        ReportedCreature creature = new("A", 0, Side.Player) { After = new ReportedState(1, 1, 0) };
        report = Report(Catch(() => _ = creature.With(null!)));
        report.Stack!.ShouldContain(l => l.StartsWith("VanillaPlusUI.Core.Reports.ReportedCreature.With+"));

        Report(new Mine()).Errors.ShouldBe(["mod:VanillaPlusUI.Core.Tests"]);
    }

    [Fact]
    public void ALongStackIsCutShort()
    {
        Exception error = Catch(() => Deep(100));

        Report(error).Stack!.Count.ShouldBe(30);

        static int Deep(int left)
        {
            return left == 0 ? throw new InvalidOperationException() : Deep(left - 1) + 1;
        }
    }

    private static ErrorReport Report(Exception error)
    {
        return ErrorReport.Of(error, ErrorEffect.Skipped, "Tick", frame => frame.GetMethod());
    }

    private static Exception Catch(Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new UnreachableException();
    }

    private sealed class Mine : Exception;
}
