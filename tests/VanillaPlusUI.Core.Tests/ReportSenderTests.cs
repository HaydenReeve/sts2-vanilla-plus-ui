using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

using Shouldly;

using VanillaPlusUI.Core.Reports;

using Xunit;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     What goes to the service, and what never does. Every address is on this machine.
/// </summary>
public class ReportSenderTests
{
    private const string OTHER = "{}";

    private readonly List<string> log = [];

    [Fact]
    public async Task ALaunchSendsAFewWrongRoundsOfEachKindAndCountsUpToItsLimit()
    {
        using FakeService service = new();
        ReportSender sender = Start(service);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => sender.SendMismatch("[1]", true)));
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => sender.SendMismatch("[2]", false)));
        // The player unticks the box and ticks it again, which doesn't start a new launch.
        sender.Stop();
        sender.Start();
        await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => sender.SendCount("[3]")));
        await sender.SendMismatch("[1]", true);

        service
            .Requests.CountBy(r => r.Body)
            .ShouldBe(
                [
                    new KeyValuePair<string, int>("[1]", 5), new KeyValuePair<string, int>("[2]", 5),
                    new KeyValuePair<string, int>("[3]", 50),
                ]
            );
        service.MostAtOnce.ShouldBe(1);
        log.ShouldBeEmpty();
    }

    [Fact]
    public async Task ALaunchSendsEachDifferentErrorOnceUpToItsLimit()
    {
        using FakeService service = new();
        ReportSender sender = new(new Uri(service.Address), log.Add);
        // Not sent, so it still can be.
        await sender.SendError("[0]");
        sender.Start();

        await Task.WhenAll(Enumerable.Range(0, 60).Select(i => sender.SendError($"[{i % 20}]")));
        await sender.SendCount(OTHER);

        service.Requests.Select(r => r.Body).ShouldBe([.. Enumerable.Range(0, 10).Select(i => $"[{i}]"), OTHER]);
    }

    /// <summary>
    ///     The service takes only these three paths, and refuses a request that doesn't give its length.
    /// </summary>
    [Fact]
    public async Task ARequestHasItsPathAndNothingThatNamesThePlayer()
    {
        using FakeService service = new();
        ReportSender sender = Start(service);
        using Activity trace = new Activity("Something that the game follows").Start();

        await sender.SendMismatch(OTHER, true);
        await sender.SendCount(OTHER);
        await sender.SendError(OTHER);

        string host = new Uri(service.Address).Authority;
        string[] headers =
        [
            "Content-Length: 2", "Content-Type: application/json", $"Host: {host}", "User-Agent: VanillaPlusUI",
        ];
        string[][] heads = service.Requests.Select(r => r.Head.Split('\n')).ToArray();
        heads
            .Select(h => h[0])
            .ShouldBe(
                [
                    "POST /v1/vanilla-plus-ui/mismatch HTTP/1.1", "POST /v1/vanilla-plus-ui/marks HTTP/1.1",
                    "POST /v1/vanilla-plus-ui/error HTTP/1.1",
                ]
            );
        heads.ShouldAllBe(h => h.Skip(1).Order().SequenceEqual(headers));
    }

    [Theory]
    [InlineData("200 OK")]
    [InlineData("400 Bad Request")]
    [InlineData("429 Too Many Requests")]
    [InlineData("502 Bad Gateway")]
    public async Task AnyOtherAnswerStopsEveryKindForTheLaunch(string status)
    {
        using FakeService service = new($"HTTP/1.1 {status}\r\nContent-Length: 0\r\n\r\n");
        ReportSender sender = Start(service);

        await Task.WhenAll(
            sender.SendCount(OTHER),
            sender.SendMismatch(OTHER, true),
            sender.SendMismatch(OTHER, false),
            sender.SendError(OTHER)
        );
        sender.Stop();
        sender.Start();
        await sender.SendCount(OTHER);

        service.Requests.Count.ShouldBe(1);
        log.ShouldHaveSingleItem().ShouldContain(status[..3]);
    }

    [Fact]
    public async Task ARedirectIsNotFollowed()
    {
        using FakeService elsewhere = new();
        using FakeService service = new(
            $"HTTP/1.1 307 Temporary Redirect\r\nLocation: {elsewhere.Address}\r\nContent-Length: 0\r\n\r\n"
        );

        await Start(service).SendMismatch(OTHER, true);

        service.Requests.Count.ShouldBe(1);
        elsewhere.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task ACookieIsNotKept()
    {
        using FakeService service = new("HTTP/1.1 204 No Content\r\nSet-Cookie: id=1\r\n\r\n");
        ReportSender sender = Start(service);

        await sender.SendCount(OTHER);
        await sender.SendCount(OTHER);

        service.Requests.Count.ShouldBe(2);
        service.Requests.ShouldAllBe(r => !r.Head.Contains("Cookie"));
    }

    /// <summary>
    ///     The answer promises a gigabyte that never comes.
    /// </summary>
    [Fact]
    public async Task TheRestOfAnAnswerIsNotAwaited()
    {
        using FakeService service = new("HTTP/1.1 200 OK\r\nContent-Length: 1000000000\r\n\r\n");
        long began = Stopwatch.GetTimestamp();

        await Start(service).SendMismatch(OTHER, true);

        Stopwatch.GetElapsedTime(began).ShouldBeLessThan(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task ASilentServiceHoldsNobodyUpAndIsGivenUp()
    {
        using FakeService service = new(null);
        ReportSender sender = Start(service);
        long began = Stopwatch.GetTimestamp();

        Task sending = sender.SendMismatch(OTHER, true);
        TimeSpan held = Stopwatch.GetElapsedTime(began);
        await sending;

        held.ShouldBeLessThan(TimeSpan.FromSeconds(1));
        Stopwatch.GetElapsedTime(began).ShouldBeInRange(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(15));
        _ = log.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ACertificateThatNobodyTrustsGetsNothing()
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 made = request.CreateSelfSigned(
            DateTimeOffset.Now.AddDays(-1),
            DateTimeOffset.Now.AddDays(1)
        );
        using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
        using FakeService service = new(certificate: certificate);

        await Start(service).SendMismatch(OTHER, true);

        service.Requests.ShouldBeEmpty();
        _ = log.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AServiceThatIsGoneIsNoFault()
    {
        FakeService service = new();
        service.Dispose();

        await Start(service).SendMismatch(OTHER, true);

        _ = log.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AReportThatTheServiceWouldRefuseForItsSizeIsNotSent()
    {
        using FakeService service = new();
        ReportSender sender = Start(service);

        await sender.SendMismatch(new string('1', ReportSender.MOST_BYTES + 1), true);
        await sender.SendMismatch(new string('1', ReportSender.MOST_BYTES), true);

        service.Requests.ShouldHaveSingleItem().Body.Length.ShouldBe(ReportSender.MOST_BYTES);
    }

    [Fact]
    public async Task NothingIsSentBeforeTheStart()
    {
        using FakeService service = new();
        ReportSender sender = new(new Uri(service.Address), log.Add);

        await sender.SendMismatch(OTHER, true);
        await sender.SendCount(OTHER);

        service.Requests.ShouldBeEmpty();
    }

    /// <summary>
    ///     The service never answers, so only the stop can end the first request before its timeout.
    /// </summary>
    [Fact]
    public async Task AStopDropsWhatIsOnItsWayAndWhatWaits()
    {
        using FakeService service = new(null);
        ReportSender sender = Start(service);
        Task[] queued = [.. Enumerable.Range(0, 5).Select(_ => sender.SendMismatch(OTHER, true))];
        while (service.Requests.IsEmpty)
            await Task.Delay(10);

        long began = Stopwatch.GetTimestamp();
        sender.Stop();
        await Task.WhenAll(queued);
        await sender.SendCount(OTHER);

        Stopwatch.GetElapsedTime(began).ShouldBeLessThan(TimeSpan.FromSeconds(3));
        service.Requests.Count.ShouldBe(1);
        // A stop by the player isn't a failure, so ticking the box again sends once more.
        log.ShouldBeEmpty();
    }

    private ReportSender Start(FakeService service)
    {
        ReportSender sender = new(new Uri(service.Address), log.Add);
        sender.Start();
        return sender;
    }
}
