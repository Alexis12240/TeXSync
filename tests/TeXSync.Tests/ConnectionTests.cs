using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using TeXSync.Distribution;

namespace TeXSync.Tests;

public sealed class ConnectionTests
{
    private static readonly IPAddress[] Both = [IPAddress.Parse("2001:db8::1"), IPAddress.Parse("2001:db8::2"), IPAddress.Parse("192.0.2.1"), IPAddress.Parse("192.0.2.2")];

    /// <summary>En una red con IPv6 roto, buscar versiones se quedaba esperando hasta «GitHub no respondió».</summary>
    [Theory]
    [InlineData(AddressFamily.InterNetworkV6)]
    [InlineData(AddressFamily.InterNetwork)]
    public async Task A_kind_of_address_that_never_answers_does_not_stop_the_other(AddressFamily broken)
    {
        var lost = new ConcurrentBag<Opened>();
        var clock = Stopwatch.StartNew();

        var opened = await Connection.FirstAsync(Both, ConnectAsync, TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);

        Assert.NotEqual(broken, opened.Address.AddressFamily);
        Assert.False(opened.Closed);
        Assert.True(SpinWait.SpinUntil(() => lost.All(o => o.Closed), TimeSpan.FromSeconds(10)));
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));

        async Task<Opened> ConnectAsync(IPAddress address, CancellationToken token)
        {
            if (address.AddressFamily != broken)
            {
                return new Opened(address);
            }

            // Tarda hasta que se le dice que pare, y aun así acaba conectando: también esa hay que cerrarla.
            await Task.Delay(Timeout.Infinite, token).ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var late = new Opened(address);
            lost.Add(late);
            return late;
        }
    }

    [Fact]
    public async Task Without_a_connection_it_says_why_and_cancelling_stops_it()
    {
        var refused = await Assert.ThrowsAsync<SocketException>(() => Connection.FirstAsync<Opened>(
            Both, (_, _) => Task.FromException<Opened>(new SocketException((int)SocketError.ConnectionRefused)), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Equal(SocketError.ConnectionRefused, refused.SocketErrorCode);

        using var stop = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Connection.FirstAsync(
            Both, async (address, token) => { await Task.Delay(Timeout.Infinite, token); return new Opened(address); }, TimeSpan.FromMilliseconds(10), stop.Token));
    }

    [Fact]
    public async Task The_app_downloads_through_it()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var answer = Task.Run(async () =>
        {
            using var client = await server.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            await using var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096], TestContext.Current.CancellationToken);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\nhola"u8.ToArray(), TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);
        using var handler = Connection.NewHandler();
        handler.UseProxy = false;
        using var http = new HttpClient(handler);

        Assert.Equal("hola", await http.GetStringAsync(new Uri($"http://localhost:{((IPEndPoint)server.LocalEndpoint).Port}/"), TestContext.Current.CancellationToken));
        await answer;
    }

    private sealed class Opened(IPAddress address) : IDisposable
    {
        public IPAddress Address { get; } = address;

        public bool Closed { get; private set; }

        public void Dispose() => Closed = true;
    }
}
