using System;
using System.Collections.Generic;

using VanillaPlusUI.Core.Reports;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

public class FailsafeTests
{
    private readonly List<string> calls = new();
    private readonly List<string> warnings = new();

    [Fact]
    public void TheFirstExceptionSwitchesTheModOffAndPutsThingsBackOnce()
    {
        Failsafe failsafe = new(() => calls.Add("put back"), action => action(), warnings.Add);

        failsafe.Run(() => calls.Add("work"));
        failsafe.Run(() => throw new InvalidOperationException("first"));
        failsafe.Run(() => calls.Add("more work"));
        failsafe.Trip(new InvalidOperationException("second"));

        Assert.True(failsafe.Tripped);
        Assert.Equal(["work", "put back"], calls);
        Assert.Contains("first", Assert.Single(warnings));
    }

    [Fact]
    public void ThingsGoBackOnlyWhenTheGameIsReady()
    {
        Action? waiting = null;
        Failsafe failsafe = new(() => calls.Add("put back"), action => waiting = action, warnings.Add);

        failsafe.Run(() => throw new InvalidOperationException());
        Assert.Empty(calls);

        waiting!();
        Assert.Equal(["put back"], calls);
    }

    [Fact]
    public void AFailureToPutThingsBackIsLogged()
    {
        Failsafe failsafe = new(() => throw new InvalidOperationException("stuck"), action => action(), warnings.Add);

        failsafe.Run(() => throw new InvalidOperationException("first"));

        Assert.Equal(2, warnings.Count);
        Assert.Contains("stuck", warnings[1]);
    }

    [Fact]
    public void NothingEscapesWhenTheLogAndTheQueueFailToo()
    {
        Failsafe failsafe = new(
            () => { },
            _ => throw new InvalidOperationException("queue"),
            _ => throw new InvalidOperationException("log")
        );

        failsafe.Run(() => throw new InvalidOperationException("first"));

        Assert.True(failsafe.Tripped);
    }

    [Fact]
    public void AQuestionThatCantBeAnsweredIsAnsweredWithNo()
    {
        Failsafe failsafe = new(() => { }, action => action(), warnings.Add);

        Assert.True(failsafe.Ask(() => true));
        Assert.False(failsafe.Ask(() => throw new InvalidOperationException()));
        Assert.False(failsafe.Ask(() => true));
    }

    [Fact]
    public void ArmingSwitchesTheModOnAgainAndEachErrorIsLoggedOnce()
    {
        Failsafe failsafe = new(() => calls.Add("put back"), action => action(), warnings.Add);

        failsafe.Run(() => throw new InvalidOperationException("first"));
        failsafe.Arm(() => calls.Add("start"));
        Assert.False(failsafe.Tripped);

        failsafe.Run(() => calls.Add("work"));
        failsafe.Run(() => throw new InvalidOperationException("second"));
        failsafe.Run(() => throw new InvalidOperationException("third"));

        Assert.True(failsafe.Tripped);
        Assert.Equal(["put back", "start", "work", "put back"], calls);
        Assert.Equal(2, warnings.Count);
        Assert.Contains("second", warnings[1]);
    }

    [Fact]
    public void AStartThatFailsSwitchesTheModOffAgain()
    {
        Failsafe failsafe = new(() => calls.Add("put back"), action => action(), warnings.Add);

        failsafe.Run(() => throw new InvalidOperationException("first"));
        failsafe.Arm(() => throw new InvalidOperationException("second"));

        Assert.True(failsafe.Tripped);
        Assert.Equal(["put back", "put back"], calls);
        Assert.Equal(2, warnings.Count);
    }

    [Fact]
    public void ArmingWaitsUntilThingsHaveGoneBack()
    {
        Action? waiting = null;
        Failsafe failsafe = new(() => calls.Add("put back"), action => waiting = action, warnings.Add);

        failsafe.Run(() => throw new InvalidOperationException());
        failsafe.Arm(() => calls.Add("too early"));
        Assert.True(failsafe.Tripped);

        waiting!();
        failsafe.Arm(() => calls.Add("start"));
        Assert.Equal(["put back", "start"], calls);
    }

    [Fact]
    public void ArmingDoesNothingWhileTheModIsOn()
    {
        Failsafe failsafe = new(() => calls.Add("put back"), action => action(), warnings.Add);

        failsafe.Arm(() => calls.Add("start"));

        Assert.Empty(calls);
    }

    [Fact]
    public void EachErrorIsReportedWithWhatItDidAndTheWorkThatThrewIt()
    {
        const string HERE = nameof(EachErrorIsReportedWithWhatItDidAndTheWorkThatThrewIt);
        List<(string, ErrorEffect, string?)> reports = [];
        Failsafe failsafe = new(
            () => throw new InvalidOperationException("stuck"),
            action => action(),
            warnings.Add,
            (error, effect, during) => reports.Add((error.Message, effect, during))
        );

        failsafe.Attempt(() => throw new InvalidOperationException("skipped"));
        failsafe.Run(() => throw new InvalidOperationException("first"));
        failsafe.Run(() => throw new InvalidOperationException("second"));

        Assert.Equal(
            [
                ("skipped", ErrorEffect.Skipped, HERE), ("first", ErrorEffect.SwitchedOff, HERE),
                ("stuck", ErrorEffect.Skipped, "FinishTrip"),
            ],
            reports
        );
    }

    [Fact]
    public void AReportThatFailsIsLogged()
    {
        Failsafe failsafe = new(
            () => { },
            action => action(),
            warnings.Add,
            (_, _, _) => throw new InvalidOperationException("report")
        );

        failsafe.Run(() => throw new InvalidOperationException("first"));

        Assert.True(failsafe.Tripped);
        Assert.Contains("report", warnings[1]);
    }

    [Fact]
    public void AnAttemptThatFailsLeavesTheModOn()
    {
        Failsafe failsafe = new(() => calls.Add("put back"), action => action(), warnings.Add);

        failsafe.Attempt(() => throw new InvalidOperationException("skipped"));

        Assert.False(failsafe.Tripped);
        Assert.Empty(calls);
        Assert.Contains("skipped", Assert.Single(warnings));
    }
}
