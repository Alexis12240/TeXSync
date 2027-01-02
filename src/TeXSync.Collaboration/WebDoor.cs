using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace TeXSync.Collaboration;

/// <summary>Cómo llegar a la puerta web de quien invita.</summary>
/// <param name="Port">Dónde escucha en su equipo.</param>
/// <param name="Outside">Qué puerto le abrió su módem; 0 si no abrió ninguno.</param>
/// <param name="Print">La huella de su certificado: solo ese equipo lo tiene.</param>
internal sealed record Door(int Port, int Outside, byte[] Print)
{
    public const int PrintLength = 16;

    /// <summary>El de las páginas seguras, el único que algunas redes dejan usar.</summary>
    public const int Usual = 443;

    /// <summary>A dónde llamar, con las direcciones del código.</summary>
    public IReadOnlyList<IPEndPoint> At(IEnumerable<IPEndPoint> places)
    {
        var doors = new List<IPEndPoint>();
        foreach (var address in places.Select(p => p.Address).Distinct())
        {
            if (Router.IsPublic(address) && address.AddressFamily == AddressFamily.InterNetwork)
            {
                // El 443 se prueba siempre: puede haberlo abierto a mano en su módem.
                doors.AddRange(new[] { Outside, Usual, Port }.Where(p => p > 0).Distinct().Select(p => new IPEndPoint(address, p)));
            }
            else
            {
                doors.Add(new IPEndPoint(address, Port));
            }
        }

        return doors;
    }
}

/// <summary>
/// La puerta web de quien invita: un servidor mínimo que solo sabe abrir un WebSocket seguro y entregar sus paquetes. Existe
/// mientras se comparte. Quien entra sin el código se queda fuera, porque sus paquetes no se pueden descifrar.
/// </summary>
internal sealed class WebDoor : IDisposable
{
    public const string Path = "/texsync";

    /// <summary>Siempre el mismo si está libre, para quien quiera abrirlo a mano en su módem.</summary>
    private const int Preferred = 45443;
    private const int MostGuests = 32;
    private const int LongestRequest = 8192;

    /// <summary>Cuánto se espera a que alguien demuestre tener el código.</summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

    private readonly TcpListener _listener;
    private readonly X509Certificate2 _certificate;
    private readonly Action<WebLink, ReadOnlyMemory<byte>> _take;
    private readonly Action<WebLink> _gone;
    private readonly CancellationTokenSource _closing = new();
    private int _guests;

    private WebDoor(TcpListener listener, X509Certificate2 certificate, Action<WebLink, ReadOnlyMemory<byte>> take, Action<WebLink> gone)
    {
        (_listener, _certificate, _take, _gone) = (listener, certificate, take, gone);
        Print = PrintOf(certificate.RawData);
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public byte[] Print { get; }

    /// <returns><c>null</c> si este equipo no deja escuchar: se sigue sin puerta.</returns>
    public static WebDoor? Open(Action<WebLink, ReadOnlyMemory<byte>> take, Action<WebLink> gone)
    {
        try
        {
            var listener = Listen(Preferred) ?? Listen(0);
            return listener is null ? null : new WebDoor(listener, NewCertificate(), take, gone);
        }
        catch (Exception exception) when (exception is CryptographicException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    public static byte[] PrintOf(byte[] certificate) => SHA256.HashData(certificate)[..Door.PrintLength];

    public void Dispose()
    {
        _closing.Cancel();
        _listener.Dispose();
        _certificate.Dispose();
    }

    private static TcpListener? Listen(int port)
    {
        var both = Socket.OSSupportsIPv6;
        var listener = new TcpListener(both ? IPAddress.IPv6Any : IPAddress.Any, port);
        try
        {
            if (both)
            {
                listener.Server.DualMode = true;
            }

            listener.Start(16);
            return listener;
        }
        catch (SocketException)
        {
            listener.Dispose();
            return null;
        }
    }

    /// <summary>Uno nuevo cada vez que se invita; no lo firma nadie porque su huella va en el código.</summary>
    private static X509Certificate2 NewCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=TeXSync", key, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(60));

        // Windows no atiende con una clave que solo está en memoria: hay que guardarla y volver a leerla.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    private async Task AcceptAsync()
    {
        while (!_closing.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_closing.Token).ConfigureAwait(false);
                if (Interlocked.Increment(ref _guests) > MostGuests)
                {
                    Interlocked.Decrement(ref _guests);
                    client.Dispose();
                    continue;
                }

                _ = ServeAsync(client);
            }
            catch (SocketException)
            {
                // Quien llamaba colgó antes de entrar.
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        limit.CancelAfter(_patience);
        try
        {
            client.NoDelay = true;
            var secure = new SslStream(client.GetStream());
            await using (secure.ConfigureAwait(false))
            {
                await secure.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, limit.Token).ConfigureAwait(false);
                if (await ReadKeyAsync(secure, limit.Token).ConfigureAwait(false) is not { } key)
                {
                    await secure.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), limit.Token).ConfigureAwait(false);
                    return;
                }

                await secure.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {Accept(key)}\r\n\r\n"), limit.Token).ConfigureAwait(false);
                using var link = new WebLink(WebSocket.CreateFromStream(secure, isServer: true, subProtocol: null, TimeSpan.FromSeconds(20)));
                using var close = _closing.Token.Register(link.Dispose);
                using var late = new Timer(_ =>
                {
                    if (!link.Proven)
                    {
                        link.Dispose();
                    }
                }, null, _patience, Timeout.InfiniteTimeSpan);
                await link.RunAsync(packet => _take(link, packet)).ConfigureAwait(false);
                _gone(link);
            }
        }
        catch (Exception exception) when (WebLink.Ends(exception))
        {
            // Algo que llamó a la puerta sin ser TeXSync, o una conexión cortada.
        }
        finally
        {
            Interlocked.Decrement(ref _guests);
            client.Dispose();
        }
    }

    /// <summary>Lee la petición, letra por letra para no pasarse a lo que venga después.</summary>
    /// <returns>La clave del WebSocket, o <c>null</c> si no pide uno aquí.</returns>
    private static async Task<string?> ReadKeyAsync(Stream stream, CancellationToken token)
    {
        var text = new StringBuilder();
        var one = new byte[1];
        while (text.Length < LongestRequest && !(text.Length > 3 && text[^1] == '\n' && text[^2] == '\r' && text[^3] == '\n'))
        {
            if (await stream.ReadAsync(one, token).ConfigureAwait(false) == 0)
            {
                return null;
            }

            text.Append((char)one[0]);
        }

        var lines = text.ToString().Split("\r\n");
        const string name = "Sec-WebSocket-Key:";
        return lines[0] == $"GET {Path} HTTP/1.1" ? lines.FirstOrDefault(l => l.StartsWith(name, StringComparison.OrdinalIgnoreCase))?[name.Length..].Trim() : null;
    }

    /// <summary>La respuesta que pide el protocolo (RFC 6455): comprueba que se entendió, no protege nada.</summary>
#pragma warning disable CA5350 // El protocolo lo fija en SHA-1.
    private static string Accept(string key) => Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
#pragma warning restore CA5350
}
