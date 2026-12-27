using System.Net;
using System.Net.Sockets;

namespace TeXSync.Distribution;

/// <summary>
/// Cómo se conecta TeXSync a Internet. Muchos sitios tienen direcciones IPv6 e IPv4, y .NET las prueba de una en una: en una red
/// que anuncia IPv6 pero no lo lleva a ninguna parte, cada una tarda unos veinte segundos en rendirse. Aquí se empieza por IPv4 y,
/// si no conecta enseguida, se prueba la siguiente sin soltar la anterior: gana la primera que conteste.
/// </summary>
public static class Connection
{
    /// <summary>Lo que se espera a una dirección antes de probar también la siguiente.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(300);

    /// <summary>Para cada <see cref="HttpClient"/> de TeXSync.</summary>
    public static SocketsHttpHandler NewHandler() => new()
    {
        ConnectCallback = async (context, token) =>
        {
            var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
            var addresses = await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false);
            return new NetworkStream(await FirstAsync(addresses, (address, stop) => ConnectAsync(new IPEndPoint(address, port), stop), Patience, token).ConfigureAwait(false), ownsSocket: true);
        },
    };

    /// <summary>La primera conexión que sale con alguna de las direcciones; las demás se cierran.</summary>
    /// <exception cref="SocketException">No conectó ninguna.</exception>
    internal static async Task<T> FirstAsync<T>(IReadOnlyCollection<IPAddress> addresses, Func<IPAddress, CancellationToken, Task<T>> connect, TimeSpan patience, CancellationToken token)
        where T : IDisposable
    {
        var waiting = new Queue<IPAddress>(InTurns(addresses));
        var trying = new List<Task<T>>();
        Exception? problem = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            while (waiting.Count > 0 || trying.Count > 0)
            {
                if (waiting.TryDequeue(out var address))
                {
                    trying.Add(connect(address, stop.Token));
                }

                var enough = Task.Delay(waiting.Count > 0 ? patience : Timeout.InfiniteTimeSpan, stop.Token);
                if (await Task.WhenAny([.. trying, enough]).ConfigureAwait(false) is not Task<T> ended)
                {
                    token.ThrowIfCancellationRequested();
                    continue;
                }

                trying.Remove(ended);
                if (ended.IsCompletedSuccessfully)
                {
                    return await ended.ConfigureAwait(false);
                }

                problem ??= ended.Exception?.InnerException;
            }

            token.ThrowIfCancellationRequested();
            throw problem ?? new SocketException((int)SocketError.HostNotFound);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            foreach (var late in trying)
            {
                _ = late.ContinueWith(
                    static task =>
                    {
                        if (task.IsCompletedSuccessfully)
                        {
                            task.Result.Dispose();
                        }
                        else
                        {
                            _ = task.Exception; // Ya no importa por qué falló.
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    /// <summary>Una IPv4, una IPv6, otra IPv4... para que la que no funcione solo haga esperar una vez.</summary>
    private static IEnumerable<IPAddress> InTurns(IReadOnlyCollection<IPAddress> addresses) =>
        addresses.GroupBy(a => a.AddressFamily).SelectMany(family => family.Select((address, turn) => (address, turn)))
            .OrderBy(a => a.turn).ThenBy(a => a.address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Select(a => a.address);

    private static async Task<Socket> ConnectAsync(IPEndPoint place, CancellationToken token)
    {
        var socket = new Socket(place.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(place, token).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
