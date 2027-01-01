using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

using VanillaPlusUI.Core.Reports;
using VanillaPlusUI.Forecast;

namespace VanillaPlusUI;

/// <summary>
///     Whether the player lets the mod report what goes wrong in it to <paramref name="address"/>. The
///     answer is no until they tick the box for it. While the address is empty, there is no box and
///     nothing to switch on.
/// </summary>
internal sealed class ReportSwitch(string address)
{
    /// <summary>
    ///     The address of the service, from its scheme to its host. After a change here, builds that
    ///     players already have still send to the old address. An empty address removes the box from the
    ///     settings.
    /// </summary>
    public const string SERVICE = "https://telemetry-receiver.haydenreeve.workers.dev";

    private static readonly SavedSwitch saved = new("reports.txt");

    /// <summary>
    ///     What sends each error from before <see cref="Restore"/>, which reads the choice that was saved.
    /// </summary>
    private readonly List<Action> early = [];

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
    ///     Whether the player has a box to tick, and has never ticked or unticked it.
    /// </summary>
    public bool IsUndecided
    {
        get
        {
            lock (early)
                return isRestored && !IsOn && saved.IsOn is null;
        }
    }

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
        lock (early)
        {
            if (isRestored)
                return;

            isRestored = true;
            if (saved.IsOn == true)
                Set(true);

            if (IsOn)
                early.ForEach(send => send());

            early.Clear();
        }
    }

    /// <summary>
    ///     Reports <paramref name="error"/>, which did <paramref name="effect"/> during the work that
    ///     <paramref name="during"/> names. It does so only if the box is ticked now, or turns out to be
    ///     when it comes on the screen. Any thread can call this.
    /// </summary>
    public void Tell(
        Exception error,
        ErrorEffect effect = ErrorEffect.Skipped,
        [CallerMemberName] string? during = null
    )
    {
        if (!IsOffered)
            return;

        lock (early)
        {
            if (IsOn)
                Send();
            else if (!isRestored && early.Count < ReportSender.MOST_ERRORS)
                early.Add(Send);
        }

        void Send()
        {
            ReportSender? sender = Sender;
            // The mod doesn't watch this task, because to report its own error could loop for good.
            _ = Task.Run(() => sender?.SendError(
                    (ErrorReport.Of(error, effect, during, Harmony.GetOriginalMethodFromStackframe) with
                    {
                        ModVersion = MismatchReader.ModVersion, GameVersion = ModHelper.GetGameVersion(),
                    }).ToJson()
                )
            );
        }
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
    ///     Saves a no, and returns whether the save worked.
    /// </summary>
    public bool Decline()
    {
        saved.Save(false);
        return saved.IsOn == false;
    }

    /// <summary>
    ///     Starts or stops following the mod's work and the rounds, and sending what comes of them.
    /// </summary>
    public void Set(bool isOn)
    {
        if (isOn && IsOffered)
        {
            Sender ??= new ReportSender(new Uri(address), message => Log.Warn($"[VanillaPlusUI] {message}"));
            Sender.Start();
            IsOn = true;
            ModEntry.Failsafe.Attempt(FollowWork);
        }
        else
        {
            IsOn = false;
            Sender?.Stop();
            ModEntry.Failsafe.LastWork?.Dispose();
            ModEntry.Failsafe.LastWork = null;
        }

        // A game update can break this, and the box must still work then.
        ModEntry.Failsafe.Attempt(FollowRounds);
    }

    private void FollowRounds()
    {
        // A round that began before the player agreed must not go out, so this starts over.
        ForecastLog.Detach();
        if (IsOn || AlwaysLogs)
            ForecastLog.Attach();
    }

    /// <summary>
    ///     Starts to keep the name of the mod's work, and reports the work that the last launch ended in.
    /// </summary>
    private void FollowWork()
    {
        if (ModEntry.Failsafe.LastWork is not null)
            return;

        ModEntry.Failsafe.LastWork = LastWork.Open(
            Path.Combine(OS.GetUserDataDir(), "VanillaPlusUI.last-work"),
            MismatchReader.ModVersion,
            ModHelper.GetGameVersion()
        );
        if (ModEntry.Failsafe.LastWork?.Crash is
            { } crash)
            _ = Sender!.SendError(crash.ToJson());
    }
}
