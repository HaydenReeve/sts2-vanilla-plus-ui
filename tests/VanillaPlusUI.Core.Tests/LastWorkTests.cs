using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

using Shouldly;

using VanillaPlusUI.Core.Reports;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     What the next launch finds in the file that names the mod's work.
/// </summary>
public sealed class LastWorkTests : IDisposable
{
    private readonly List<LastWork> opened = [];
    private readonly string path = Path.GetTempFileName();

    /// <inheritdoc/>
    public void Dispose()
    {
        opened.ForEach(End);
        File.Delete(path);
    }

    /// <summary>
    ///     The update between the two launches isn't to blame.
    /// </summary>
    [Fact]
    public void ACrashDuringWorkIsReportedOnceWithTheVersionsOfItsLaunch()
    {
        LastWork work = Open("0.1.2", "v0.115.0");
        work.Enter("ALongerNameThanTheNext");
        work.Exit();
        work.Enter("Tick");
        work.Enter("Point");
        work.Exit();
        End(work);

        LastWork next = Open("0.1.3", "v0.116.0");

        next.Crash.ShouldBe(
            new ErrorReport
            {
                Effect = ErrorEffect.EndedDuring, During = "Tick", ModVersion = "0.1.2", GameVersion = "v0.115.0",
            }
        );
        End(next);
        Open().Crash.ShouldBeNull();
    }

    [Fact]
    public void ALaunchThatEndsBetweenWorkReportsNothing()
    {
        LastWork work = Open();
        work.Crash.ShouldBeNull();
        work.Enter("Tick");
        work.Enter(null);
        work.Exit();
        work.Exit();
        // This one was under way when the file was opened.
        work.Exit();
        End(work);

        Open().Crash.ShouldBeNull();
    }

    [Fact]
    public void ATickTakenAwayDuringWorkLeavesNothingToReport()
    {
        LastWork work = Open();
        work.Enter("Tick");
        work.Dispose();

        Open().Crash.ShouldBeNull();
    }

    [Fact]
    public void AFileOfAnotherLengthAndALongNameAreNoFault()
    {
        File.WriteAllText(path, new string('x', 5000));
        LastWork work = Open(new string('1', 100));
        work.Enter("Tick");
        End(work);

        Open().Crash!.ModVersion.ShouldBe(new string('1', 64));
    }

    [Fact]
    public void ASecondCopyOfTheGameLeavesTheFileAlone()
    {
        LastWork work = Open();
        work.Enter("Tick");

        LastWork.Open(path, null, null).ShouldBeNull();

        End(work);
        Open().Crash!.During.ShouldBe("Tick");
    }

    [Fact]
    public void WorkInTheBackgroundDoesNotCount()
    {
        LastWork work = Open();

        Thread background = new(() => work.Enter("Background"));
        background.Start();
        background.Join();

        End(work);
        Open().Crash.ShouldBeNull();
    }

    private LastWork Open(string? modVersion = null, string? gameVersion = null)
    {
        LastWork work = LastWork.Open(path, modVersion, gameVersion).ShouldNotBeNull();
        opened.Add(work);
        return work;
    }

    /// <summary>
    ///     Closes the file as the system does when the game crashes, with whatever is in it.
    /// </summary>
    private static void End(LastWork work)
    {
        foreach (IDisposable open in typeof(LastWork)
                     .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                     .Select(f => f.GetValue(work))
                     .OfType<IDisposable>())
            open.Dispose();
    }
}
