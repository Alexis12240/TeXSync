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

        var opened = await Connection.FirstAsync(new Route().Order(Both), ConnectAsync, TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);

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
        var route = new Route();
        using var http = Client(route);

        Assert.Equal("hola", await http.GetStringAsync(new Uri($"http://localhost:{((IPEndPoint)server.LocalEndpoint).Port}/"), TestContext.Current.CancellationToken));
        await answer;
    }

    [Fact]
    public void A_kind_chosen_by_hand_is_the_only_one_used_unless_the_site_lacks_it()
    {
        var route = new Route();
        Assert.Equal([Both[2], Both[0], Both[3], Both[1]], route.Order(Both));

        route.Choice = AddressChoice.IPv6;
        Assert.Equal([Both[0], Both[1]], route.Order(Both));
        Assert.Equal([Both[2]], route.Order([Both[2]]));
    }

    /// <summary>Conecta, manda un trozo y se calla, o lo manda gota a gota: hay que seguir por la otra desde donde iba.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_download_that_goes_badly_continues_through_the_other_kind(bool drips)
    {
        var token = TestContext.Current.CancellationToken;
        var whole = new byte[600_000];
        new Random(1).NextBytes(whole);
        using var four = new TcpListener(IPAddress.Loopback, 0);
        four.Start();
        using var six = new TcpListener(IPAddress.Loopback, 0); // Hace de IPv6, que no hay en todos los equipos.
        six.Start();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var asked = new ConcurrentQueue<string>();
        _ = ServeAsync(four, "4", bad: true);
        _ = ServeAsync(six, "6", bad: false);
        var route = new Route { Resolve = (_, _) => Task.FromResult(Both), Connect = ConnectAsync };
        using var http = Client(route);
        using var file = new MemoryStream();

        await Download.FetchAsync(http, route, new(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(drips ? 20_000 : 300), TimeSpan.FromMilliseconds(400), 100_000), new Uri($"http://prueba.invalid/a"), file, whole.Length, null, token);

        Assert.Equal(whole, file.ToArray());
        Assert.Equal(["4 0", "6"], asked.Select((a, i) => i == 0 ? a : a[..1]));
        Assert.NotEqual("6 0", asked.Last()); // Lo que ya había no se vuelve a bajar.
        Assert.Equal(AddressFamily.InterNetworkV6, route.Current);
        await stop.CancelAsync();

        async Task<Socket> ConnectAsync(IPEndPoint place, CancellationToken token)
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync((place.AddressFamily == AddressFamily.InterNetworkV6 ? six : four).LocalEndpoint, token);
            return socket;
        }

        async Task ServeAsync(TcpListener server, string name, bool bad)
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await server.AcceptTcpClientAsync(stop.Token);
                await using var stream = client.GetStream();
                var buffer = new byte[4096];
                var request = System.Text.Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer, stop.Token));
                var from = request.IndexOf("bytes=", StringComparison.Ordinal) is > 0 and var at ? int.Parse(request[(at + 6)..request.IndexOf('-', at)], System.Globalization.CultureInfo.InvariantCulture) : 0;
                asked.Enqueue($"{name} {from}");
                await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {(from > 0 ? "206 Partial Content" : "200 OK")}\r\nContent-Length: {whole.Length - from}\r\nConnection: close\r\n\r\n"), stop.Token);
                for (var sent = from; bad; sent += 1000)
                {
                    await stream.WriteAsync(whole.AsMemory(sent, 1000), stop.Token);
                    await Task.Delay(drips ? 50 : Timeout.Infinite, stop.Token);
                }

                await stream.WriteAsync(whole.AsMemory(from), stop.Token);
            }
        }
    }

    private static HttpClient Client(Route route)
    {
        var handler = route.NewHandler();
        handler.UseProxy = false;
        return new HttpClient(new SecondTry(route, handler, TimeSpan.FromSeconds(8)));
    }

    private sealed class Opened(IPAddress address) : IDisposable
    {
        public IPAddress Address { get; } = address;

        public bool Closed { get; private set; }

        public void Dispose() => Closed = true;
    }
}
