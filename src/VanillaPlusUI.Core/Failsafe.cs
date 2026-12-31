using System;
using System.Runtime.CompilerServices;

using VanillaPlusUI.Core.Frames;
using VanillaPlusUI.Core.Reports;

namespace VanillaPlusUI.Core;

/// <summary>
///     Runs the mod's code so that no exception reaches the game. One exception trips it: whatever the
///     mod changed goes back, and nothing it is given runs until <see cref="Arm"/>.
/// </summary>
public sealed class Failsafe
{
    private readonly Action<Action> later;
    private readonly Action putBack;
    private readonly Action<Exception, ErrorEffect, string?>? report;
    private readonly Action<string> warn;

    private bool puttingBack;

    /// <summary>
    ///     Whether an exception has switched the mod off.
    /// </summary>
    public bool Tripped { get; private set; }

    /// <summary>
    ///     Where the name of the work in progress goes, or <see langword="null"/> when nothing keeps it.
    /// </summary>
    public LastWork? LastWork { get; set; }

    /// <summary>
    ///     Creates a failsafe that calls <paramref name="putBack"/> through <paramref name="later"/> when
    ///     it trips, so the game first finishes what it was doing. <paramref name="report"/> gets each
    ///     exception, what it did to the mod, and the name of the work that threw it.
    /// </summary>
    public Failsafe(
        Action putBack,
        Action<Action> later,
        Action<string> warn,
        Action<Exception, ErrorEffect, string?>? report = null
    )
    {
        this.report = report;
        this.putBack = putBack;
        this.later = later;
        this.warn = warn;
    }

    /// <summary>
    ///     Runs <paramref name="work"/> unless the failsafe has tripped, and trips it when the work
    ///     throws. <paramref name="entry"/> names it for <see cref="ModTime"/> and <see cref="LastWork"/>.
    /// </summary>
    public void Run(Action work, [CallerMemberName] string? entry = null)
    {
        if (Tripped)
            return;

        Enter(entry);

        try
        {
            work();
        }
        catch (Exception ex)
        {
            Trip(ex, entry: entry);
        }

        Exit();
    }

    /// <summary>
    ///     Returns the answer to <paramref name="question"/>, or <see langword="false"/> when the failsafe
    ///     has tripped or trips on it. <paramref name="entry"/> names it for <see cref="ModTime"/>.
    /// </summary>
    public bool Ask(Func<bool> question, [CallerMemberName] string? entry = null)
    {
        bool answer = false;
        Run(() => answer = question(), entry);
        return answer;
    }

    /// <summary>
    ///     Runs <paramref name="work"/> whether or not the failsafe has tripped, and only logs when it
    ///     throws. For work that must not stop the steps after it. <paramref name="entry"/> names it for
    ///     <see cref="ModTime"/> and <see cref="LastWork"/>.
    /// </summary>
    public void Attempt(Action work, [CallerMemberName] string? entry = null)
    {
        Enter(entry);

        try
        {
            work();
        }
        catch (Exception ex)
        {
            Warn($"A step failed and was skipped: {ex}");
            Report(ex, ErrorEffect.Skipped, entry);
        }

        Exit();
    }

    /// <summary>
    ///     Switches the mod off because of <paramref name="cause"/>, until <see cref="Arm"/>.
    ///     <paramref name="entry"/> names the work that threw it.
    /// </summary>
    public void Trip(
        Exception cause,
        ErrorEffect effect = ErrorEffect.SwitchedOff,
        [CallerMemberName] string? entry = null
    )
    {
        if (Tripped)
            return;

        Tripped = true;
        puttingBack = true;
        Warn($"Switched off by an error: {cause}");
        Report(cause, effect, entry);
        Attempt(() => later(FinishTrip));
    }

    /// <summary>
    ///     Switches the mod on again with <paramref name="start"/>, which can trip it again. It does
    ///     nothing unless the failsafe has tripped and whatever the mod changed has gone back.
    /// </summary>
    public void Arm(Action start)
    {
        if (!Tripped || puttingBack)
            return;

        Tripped = false;
        Run(start);
    }

    private void FinishTrip()
    {
        Attempt(putBack);
        puttingBack = false;
    }

    private void Enter(string? entry)
    {
        ModTime.Enter(entry);
        LastWork?.Enter(entry);
    }

    private void Exit()
    {
        LastWork?.Exit();
        ModTime.Exit();
    }

    private void Report(Exception error, ErrorEffect effect, string? entry)
    {
        try
        {
            report?.Invoke(error, effect, entry);
        }
        catch (Exception ex)
        {
            Warn($"An error couldn't be reported: {ex}");
        }
    }

    private void Warn(string message)
    {
        try
        {
            warn(message);
        }
        catch (Exception)
        {
            // There is nowhere left to report it, and it still can't reach the game.
        }
    }
}
