using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace TeXSync.Collaboration;

/// <summary>
/// Una conexión web segura (WebSocket sobre TLS) que lleva los mismos paquetes que la directa, ya cifrados. Es la de cualquier
/// página, así que pasa por las redes que solo dejan navegar y por su proxy, si lo tienen configurado.
/// </summary>
internal sealed class WebLink : IDisposable
{
    /// <summary>Un paquete nunca pasa de esto; algo mayor no viene de TeXSync.</summary>
    public const int LongestPacket = 2048;

    /// <summary>Con más en espera, la red va lenta: lo que solo importa ahora ya no se manda.</summary>
    private const int Crowded = 48;

    private readonly WebSocket _socket;
    private readonly Channel<byte[]> _out = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private readonly CancellationTokenSource _closing = new();

    public WebLink(WebSocket socket) => _socket = socket;

    /// <summary>Si por aquí llegó algo de alguien que tiene el código.</summary>
    public bool Proven { get; set; }

    public bool Closed => _closing.IsCancellationRequested;

    /// <summary>Lo que no cabe se pierde, como un paquete en la red: lo importante se repite.</summary>
    public void Send(ReadOnlySpan<byte> packet, bool onlyNow)
    {
        if (!onlyNow || _out.Reader.Count < Crowded)
        {
            _out.Writer.TryWrite(packet.ToArray());
        }
    }

    /// <summary>Entrega lo que llega hasta que se cierra.</summary>
    public async Task RunAsync(Action<ReadOnlyMemory<byte>> take)
    {
        var sending = SendAllAsync();
        try
        {
            var buffer = new byte[LongestPacket];
            while (!Closed)
            {
                var got = await _socket.ReceiveAsync(buffer.AsMemory(), _closing.Token).ConfigureAwait(false);
                if (got.MessageType != WebSocketMessageType.Binary || !got.EndOfMessage)
                {
                    break;
                }

                take(buffer.AsMemory(0, got.Count));
            }
        }
        catch (Exception exception) when (Ends(exception))
        {
            // Se cortó: quien la usaba busca otro camino.
        }

        Dispose();
        await sending.ConfigureAwait(false);
        _socket.Dispose();
    }

    /// <summary>La cierra sin esperar a nadie.</summary>
    public void Dispose() => _ = _closing.CancelAsync();

    /// <summary>Cierra una que no se llegó a usar.</summary>
    public void Abandon()
    {
        Dispose();
        _socket.Dispose();
    }

    /// <summary>La cierra cuando lo que iba en camino ya llegó por el otro lado.</summary>
    public void CloseSoon() => _closing.CancelAfter(3000);

    /// <summary>Se conecta a la puerta de quien invitó. Solo vale si enseña el certificado que venía en el código.</summary>
    /// <returns><c>null</c> si no contesta o no es quien invitó.</returns>
    public static async Task<WebLink?> DialAsync(IPEndPoint place, byte[] print, CancellationToken token)
    {
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            certificate is not null && WebDoor.PrintOf(certificate.GetRawCertData()).AsSpan().SequenceEqual(print);
        if (!Router.IsPublic(place.Address))
        {
            socket.Options.Proxy = null; // En la misma red no hace falta salir por el proxy.
        }

        try
        {
            await socket.ConnectAsync(new Uri($"wss://{place}{WebDoor.Path}"), token).ConfigureAwait(false);
            return new WebLink(socket);
        }
        catch (Exception exception) when (Ends(exception) || exception is UriFormatException)
        {
            socket.Dispose();
            return null;
        }
    }

    internal static bool Ends(Exception exception) =>
        exception is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException or CryptographicException
            or System.Security.Authentication.AuthenticationException or System.Net.Sockets.SocketException or System.Net.Http.HttpRequestException;

    private async Task SendAllAsync()
    {
        try
        {
            await foreach (var packet in _out.Reader.ReadAllAsync(_closing.Token).ConfigureAwait(false))
            {
                await _socket.SendAsync(packet.AsMemory(), WebSocketMessageType.Binary, true, _closing.Token).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (Ends(exception))
        {
            Dispose();
        }
    }
}
