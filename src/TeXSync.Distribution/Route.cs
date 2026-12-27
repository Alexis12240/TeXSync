using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace TeXSync.Distribution;

/// <summary>Con qué direcciones se conecta TeXSync.</summary>
public enum AddressChoice
{
    /// <summary>La que mejor funcione en cada momento.</summary>
    Automatic,
    IPv4,
    IPv6,
}

/// <summary>
/// Qué direcciones se prueban primero. En automático se empieza por IPv4, se recuerda la última que conectó y se cambia a la
/// otra cuando deja de responder o va demasiado lenta.
/// </summary>
internal sealed class Route
{
    /// <summary>Lo que se espera a una dirección antes de probar también la siguiente.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(300);

    /// <summary>De cada sitio, si tiene de las dos.</summary>
    private readonly ConcurrentDictionary<string, bool> _both = new(StringComparer.OrdinalIgnoreCase);

    private AddressChoice _choice;

    public AddressChoice Choice
    {
        get => _choice;
        set
        {
            _choice = value;
            Preferred = value == AddressChoice.IPv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
            Current = null;
            Left = false;
        }
    }

    /// <summary>Las que se prueban primero.</summary>
    public AddressFamily Preferred { get; private set; } = AddressFamily.InterNetwork;

    /// <summary>Con las que se conectó la última vez; <c>null</c> si todavía no.</summary>
    public AddressFamily? Current { get; private set; }

    /// <summary>En automático, se dejó una de las dos porque rendía mal.</summary>
    public bool Left { get; private set; }

    /// <summary>Las direcciones de un sitio; las pruebas ponen las suyas.</summary>
    public Func<string, CancellationToken, Task<IPAddress[]>> Resolve { get; init; } = Dns.GetHostAddressesAsync;

    public Func<IPEndPoint, CancellationToken, Task<Socket>> Connect { get; init; } = ConnectAsync;

    public SocketsHttpHandler NewHandler() => new()
    {
        ConnectCallback = async (context, token) =>
        {
            var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
            var addresses = await Resolve(host, token).ConfigureAwait(false);
            _both[host] = addresses.DistinctBy(a => a.AddressFamily).Skip(1).Any();
            var opened = await Connection.FirstAsync(Order(addresses), async (address, stop) => new Opened(await Connect(new IPEndPoint(address, port), stop).ConfigureAwait(false), address.AddressFamily), Patience, token).ConfigureAwait(false);
            Current = opened.Family;
            if (Choice == AddressChoice.Automatic)
            {
                Preferred = Current.Value;
            }

            return new NetworkStream(opened.Socket, ownsSocket: true);
        },
    };

    /// <summary>
    /// Una de las preferidas, una de las otras, otra de las preferidas... para que las que no funcionen solo hagan esperar una vez.
    /// Si se eligió una clase a mano, solo esa; pero en un sitio que no la tiene, la que haya.
    /// </summary>
    internal IReadOnlyList<IPAddress> Order(IReadOnlyCollection<IPAddress> addresses)
    {
        var chosen = Choice == AddressChoice.Automatic ? [] : addresses.Where(a => a.AddressFamily == Preferred).ToList();
        return chosen.Count > 0 ? chosen
            : [.. addresses.GroupBy(a => a.AddressFamily).SelectMany(family => family.Select((address, turn) => (address, turn)))
                .OrderBy(a => a.turn).ThenBy(a => a.address.AddressFamily == Preferred ? 0 : 1).Select(a => a.address)];
    }

    /// <summary>Este sitio se puede probar con la otra clase de direcciones.</summary>
    public bool CanSwitch(Uri? place) => Choice == AddressChoice.Automatic && place is not null && _both.GetValueOrDefault(place.IdnHost);

    /// <summary>Las próximas conexiones empiezan por la otra clase.</summary>
    public void Switch()
    {
        Preferred = Preferred == AddressFamily.InterNetwork ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
        Left = true;
    }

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

    private sealed record Opened(Socket Socket, AddressFamily Family) : IDisposable
    {
        public void Dispose() => Socket.Dispose();
    }
}

/// <summary>
/// Una red puede dejar conectar por IPv6 y perder después lo que llega. Si un sitio no contesta en un rato, se le vuelve a
/// preguntar una vez por la otra clase de direcciones.
/// </summary>
internal sealed class SecondTry(Route route, HttpMessageHandler inner, TimeSpan patience) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get || route.Choice != AddressChoice.Automatic)
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        using var first = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        first.CancelAfter(patience);
        try
        {
            return await base.SendAsync(request, first.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException && !cancellationToken.IsCancellationRequested)
        {
            if (route.CanSwitch(request.RequestUri))
            {
                route.Switch();
            }
            else if (exception is HttpRequestException)
            {
                throw;
            }
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
