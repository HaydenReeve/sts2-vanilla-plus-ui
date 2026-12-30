using System;

using MegaCrit.Sts2.Core.Logging;

using VanillaPlusUI.Core.Reports;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI;

/// <summary>
///     Whether the player lets the mod send its wrong forecasts to <paramref name="address"/>. The
///     answer is no until they tick the box for it. While the address is empty, there is no box and
///     nothing to switch on.
/// </summary>
internal sealed class ReportSwitch(string address)
{
    /// <summary>
    ///     The address of the service, from its scheme to its host. It is empty until the service runs.
    ///     Fill it in, and take out the sentences in the README and the Workshop text that say that the
    ///     service doesn't run.
    /// </summary>
    public const string SERVICE = "";

    private static readonly SavedSwitch saved = new("reports.txt");

    private bool isRestored;

    /// <summary>
    ///     Whether the log follows the rounds with the box unticked too, as in debug and play-test builds.
    /// </summary>
    public bool AlwaysLogs { get; init; }

    /// <summary>
    ///     Whether there is somewhere to send reports.
    /// </summary>
    public bool IsOffered => address.Length > 0;

    /// <summary>Whether the box is ticked.</summary>
    public bool IsOn { get; private set; }

    /// <summary>
    ///     What sends the reports, or <see langword="null"/> until the box is ticked in this launch. It
    ///     stays after that to keep its limits for the whole launch.
    /// </summary>
    public ReportSender? Sender { get; private set; }

    /// <summary>
    ///     Goes on as the player left the box in the last launch. The first box on the screen calls this,
    ///     so nothing is sent for a player who has no box to untick.
    /// </summary>
    public void Restore()
    {
        if (isRestored)
            return;

        isRestored = true;
        if (saved.IsOn == true)
            Set(true);
    }

    /// <summary>
    ///     Does what the tickbox does, and remembers it for the next launch.
    /// </summary>
    public void Switch()
    {
        Set(!IsOn);
        saved.Save(IsOn);
    }

    /// <summary>
    ///     Starts or stops following the rounds and sending what comes of them.
    /// </summary>
    public void Set(bool isOn)
    {
        IsOn = isOn && IsOffered;
        // What was counted before the player agreed doesn't go into the next count, so this starts over.
        ForecastLog.Detach();
        if (IsOn || AlwaysLogs)
            ForecastLog.Attach();

        if (IsOn)
        {
            Sender ??= new ReportSender(new Uri(address), message => Log.Warn($"[VanillaPlusUI] {message}"));
            Sender.Start();
        }
        else
            Sender?.Stop();
    }
}
