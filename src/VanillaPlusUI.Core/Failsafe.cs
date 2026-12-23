using System;

namespace VanillaPlusUI.Core;

/// <summary>
///     Runs the mod's code so that no exception reaches the game. The first one trips it for good:
///     nothing it is given runs after that, and whatever the mod changed goes back once.
/// </summary>
public sealed class Failsafe
{
    private readonly Action<Action> later;
    private readonly Action putBack;
    private readonly Action<string> warn;

    /// <summary>
    ///     Whether an exception has switched the mod off.
    /// </summary>
    public bool Tripped { get; private set; }

    /// <summary>
    ///     Creates a failsafe that calls <paramref name="putBack"/> through <paramref name="later"/> when
    ///     it trips, so the game first finishes what it was doing.
    /// </summary>
    public Failsafe(Action putBack, Action<Action> later, Action<string> warn)
    {
        this.putBack = putBack;
        this.later = later;
        this.warn = warn;
    }

    /// <summary>
    ///     Runs <paramref name="work"/> unless the failsafe has tripped, and trips it when the work
    ///     throws.
    /// </summary>
    public void Run(Action work)
    {
        if (Tripped)
            return;

        try
        {
            work();
        }
        catch (Exception ex)
        {
            Trip(ex);
        }
    }

    /// <summary>
    ///     Returns the answer to <paramref name="question"/>, or <see langword="false"/> when the failsafe
    ///     has tripped or trips on it.
    /// </summary>
    public bool Ask(Func<bool> question)
    {
        bool answer = false;
        Run(() => answer = question());
        return answer;
    }

    /// <summary>
    ///     Runs <paramref name="work"/> whether or not the failsafe has tripped, and only logs when it
    ///     throws. For work that must not stop the steps after it.
    /// </summary>
    public void Attempt(Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            Warn($"A step failed and was skipped: {ex}");
        }
    }

    /// <summary>
    ///     Switches the mod off for the rest of the session because of <paramref name="cause"/>.
    /// </summary>
    public void Trip(Exception cause)
    {
        if (Tripped)
            return;

        Tripped = true;
        Warn($"Switched off for the rest of the session: {cause}");
        Attempt(() => later(() => Attempt(putBack)));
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
