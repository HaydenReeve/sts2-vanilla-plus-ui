using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VanillaPlusUI.Core.Tests;

/// <summary>
///     Stands in for the service that receives the reports. It listens on this machine alone.
/// </summary>
internal sealed class FakeService : IDisposable
{
    public const string TAKEN = "HTTP/1.1 204 No Content\r\n\r\n";

    private readonly string? answer;
    private readonly X509Certificate2? certificate;
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private int atOnce;

    public string Address { get; }

    /// <summary>
    ///     The most requests that were open together.
    /// </summary>
    public int MostAtOnce { get; private set; }

    /// <summary>
    ///     The first line and the headers of each request, and its body.
    /// </summary>
    public ConcurrentQueue<(string Head, string Body)> Requests { get; } = [];

    /// <summary>
    ///     Starts to listen. Each request gets <paramref name="answer"/>, or none when that is
    ///     <see langword="null"/>.
    /// </summary>
    public FakeService(string? answer = TAKEN, X509Certificate2? certificate = null)
    {
        (this.answer, this.certificate) = (answer, certificate);
        listener.Start();
        string scheme = certificate is null ? "http" : "https";
        Address = $"{scheme}://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        // On the test's own context, this could move the next test to a thread that isn't the game's.
        _ = Task.Run(Listen);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
    }

    private async Task Listen()
    {
        while (!stop.IsCancellationRequested)
            _ = Serve(await listener.AcceptTcpClientAsync(stop.Token));
    }

    private async Task Serve(TcpClient caller)
    {
        using TcpClient open = caller;
        Stream stream = open.GetStream();

        if (certificate is not null)
        {
            SslStream secure = new(stream);
            await secure.AuthenticateAsServerAsync(certificate);
            stream = secure;
        }

        using StreamReader reader = new(stream, Encoding.UTF8);

        while (await reader.ReadLineAsync(stop.Token) is
               { } line)
        {
            StringBuilder head = new(line);
            int length = 0;

            while (await reader.ReadLineAsync(stop.Token) is
                   {
                       Length: > 0,
                   } header)
            {
                _ = head.Append('\n').Append(header);
                if (header.StartsWith("Content-Length: ", StringComparison.Ordinal))
                    length = int.Parse(header[16..]);
            }

            // Every body in these tests is ASCII, so it has as many characters as bytes.
            char[] body = new char[length];
            _ = await reader.ReadBlockAsync(body, stop.Token);
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref atOnce));
            Requests.Enqueue((head.ToString(), new string(body)));
            await Task.Delay(20, stop.Token);
            _ = Interlocked.Decrement(ref atOnce);
            if (answer is null)
                await Task.Delay(Timeout.Infinite, stop.Token);

            await stream.WriteAsync(Encoding.ASCII.GetBytes(answer!), stop.Token);
        }
    }
}
