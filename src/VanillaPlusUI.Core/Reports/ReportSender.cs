using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VanillaPlusUI.Core.Reports;

/// <summary>
///     Sends reports to the service in the background, one at a time, from <see cref="Start"/> until
///     <see cref="Stop"/>. Each launch of the game has one sender, and its limits last for the whole
///     launch. It sends nothing more after a failed request or an answer other than <c>204</c>, and it
///     never reads an answer's body.
/// </summary>
public sealed class ReportSender
{
    /// <summary>
    ///     The most counts in one launch. By a rough estimate, a full run has 25 fights, so this covers
    ///     two runs in one sitting. It also stops a faulty release from flooding the service.
    /// </summary>
    public const int MOST_COUNTS = 50;

    /// <summary>
    ///     The most errors in one launch, each different from the others.
    /// </summary>
    public const int MOST_ERRORS = 10;

    /// <summary>
    ///     The most wrong rounds in one launch, with a <c>?</c> and again without.
    /// </summary>
    public const int MOST_MISMATCHES = 5;

    /// <summary>
    ///     The largest report that the service takes.
    /// </summary>
    public const int MOST_BYTES = 131_072;

    private readonly HttpClient client = new(
        new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            // Without this, the headers of a request can include a trace ID that the game or another mod started.
            ActivityHeadersPropagator = null,
        }
    ) { Timeout = TimeSpan.FromSeconds(5) };

    private readonly Lock gate = new();

    /// <summary>
    ///     The errors that this launch has already tried to send.
    /// </summary>
    private readonly HashSet<string> known = [];

    private readonly Action<string> log;
    private readonly Uri service;

    private int counts;
    private int errors;
    private volatile bool hasFailed;
    private Task last = Task.CompletedTask;
    private int marked;
    private int unmarked;

    /// <summary>
    ///     What <see cref="Stop"/> cancels, or <see langword="null"/> while nothing may be sent.
    /// </summary>
    private CancellationTokenSource? wanted;

    /// <summary>
    ///     Creates a stopped sender to <paramref name="service"/>. It tells <paramref name="log"/> why it
    ///     sends nothing more after a failure.
    /// </summary>
    public ReportSender(Uri service, Action<string> log)
    {
        this.service = service;
        this.log = log;
        // Cloudflare can refuse a sender that doesn't name itself.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VanillaPlusUI");
    }

    /// <summary>
    ///     Lets reports go out, as far as the limits of this launch allow.
    /// </summary>
    public void Start()
    {
        lock (gate)
            wanted ??= new CancellationTokenSource();
    }

    /// <summary>
    ///     Drops the report on its way and those that wait, and sends nothing until <see cref="Start"/>.
    /// </summary>
    public void Stop()
    {
        lock (gate)
        {
            // The game's own thread calls this, and CancelAsync keeps the cancellation's callbacks off it.
            _ = wanted?.CancelAsync();
            wanted = null;
        }
    }

    /// <summary>
    ///     Queues the report of a wrong round, and returns at once. The task ends once it is sent or
    ///     dropped.
    /// </summary>
    public Task SendMismatch(string report, bool isUnmarked)
    {
        return Send("mismatch", report, ref isUnmarked ? ref unmarked : ref marked, MOST_MISMATCHES);
    }

    /// <summary>
    ///     Queues the count of a fight, and returns at once. The task ends once it is sent or dropped.
    /// </summary>
    public Task SendCount(string count)
    {
        return Send("marks", count, ref counts, MOST_COUNTS);
    }

    /// <summary>
    ///     Queues the report of an error, unless this launch has queued the same one before, and returns
    ///     at once. The task ends once it is sent or dropped.
    /// </summary>
    public Task SendError(string report)
    {
        lock (gate)
        {
            return wanted is null || !known.Add(report)
                ? Task.CompletedTask
                : Send("error", report, ref errors, MOST_ERRORS);
        }
    }

    private Task Send(string path, string text, ref int sent, int most)
    {
        byte[] body = Encoding.UTF8.GetBytes(text);

        lock (gate)
        {
            if (wanted is null || hasFailed || sent >= most || body.Length > MOST_BYTES)
                return Task.CompletedTask;

            sent++;
            Uri address = new(service, $"/v1/vanilla-plus-ui/{path}");
            return last = SendAfter(last, address, body, wanted.Token);
        }
    }

    private async Task SendAfter(Task previous, Uri address, byte[] body, CancellationToken stop)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        if (hasFailed || stop.IsCancellationRequested)
            return;

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, address);
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using HttpResponseMessage answer = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop)
                .ConfigureAwait(false);
            if (answer.StatusCode != HttpStatusCode.NoContent)
                Fail($"it answered {(int)answer.StatusCode}");
        }
        catch (Exception ex)
        {
            // Nothing about a report is worth a fault in the player's game.
            if (!stop.IsCancellationRequested)
                Fail(ex.Message);
        }
    }

    private void Fail(string cause)
    {
        hasFailed = true;
        log($"The service didn't take a report, so nothing more is sent until the next launch: {cause}");
    }
}
