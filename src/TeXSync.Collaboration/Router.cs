using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace TeXSync.Collaboration;

/// <summary>
/// Pedirle al módem que deje llegar conexiones a este equipo mientras se comparte, con lo que los módems ya entienden: NAT-PMP
/// (RFC 6886) y UPnP IGD. El permiso dura una hora y se renueva; al dejar de compartir se quita. Si el módem no quiere, o el
/// proveedor pone otro módem en medio, no se insiste.
/// </summary>
internal sealed class Router : IAsyncDisposable
{
    private const uint Lease = 3600;
    private const string Name = "TeXSync";
    private const int LongestAnswer = 256 * 1024;

    private readonly CancellationTokenSource _closing = new();
    private readonly Func<uint, CancellationToken, Task> _map;
    private readonly Task _renewing;

    private Router(IPAddress address, int port, int direct, Func<uint, CancellationToken, Task> map)
    {
        (Address, Port, Direct, _map) = (address, port, direct, map);
        _renewing = RenewAsync();
    }

    /// <summary>La dirección del módem en internet.</summary>
    public IPAddress Address { get; }

    /// <summary>El puerto que abrió para la puerta web.</summary>
    public int Port { get; }

    /// <summary>El que abrió para llegar directo; 0 si no quiso.</summary>
    public int Direct { get; }

    /// <summary>Dónde se busca al módem; en las pruebas, uno de mentira.</summary>
    internal static IPEndPoint Search { get; set; } = new(IPAddress.Parse("239.255.255.250"), 1900);

    internal static int PmpPort { get; set; } = 5351;

    /// <returns><c>null</c> si no abrió nada que sirva desde internet.</returns>
    /// <param name="port">Dónde está la puerta web en este equipo.</param>
    /// <param name="direct">Dónde recibe lo directo.</param>
    /// <param name="seen">Con qué dirección se nos ve desde internet, si se sabe.</param>
    public static async Task<Router?> OpenAsync(int port, int direct, Func<IPAddress?> seen, CancellationToken token)
    {
        foreach (var (own, gateway) in Gateways())
        {
            var (pmp, upnp) = (Pmp.FindAsync(own, gateway, token), Upnp.FindAsync(own, gateway, token));
            foreach (var box in new[] { await pmp.ConfigureAwait(false), await upnp.ConfigureAwait(false) })
            {
                // Detrás de otro módem, el del proveedor, abrir este no sirve de nada.
                if (box is null || !IsPublic(box.Address) || (seen() is { } known && !known.Equals(box.Address)))
                {
                    continue;
                }

                foreach (var outside in new[] { Door.Usual, 8443, port })
                {
                    if (await box.MapAsync(false, port, outside, Lease, token).ConfigureAwait(false) is > 0 and var opened)
                    {
                        var straight = await box.MapAsync(true, direct, direct, Lease, token).ConfigureAwait(false);
                        return new Router(box.Address, opened, straight, (lease, stop) => Task.WhenAll(
                            box.MapAsync(false, port, opened, lease, stop),
                            straight > 0 || lease == 0 ? box.MapAsync(true, direct, direct, lease, stop) : Task.CompletedTask)); // Al cerrar, también lo que no contestó.
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Si es una dirección a la que se llega desde internet.</summary>
    public static bool IsPublic(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address is { IsIPv6LinkLocal: false, IsIPv6UniqueLocal: false, IsIPv6Multicast: false } && !IPAddress.IsLoopback(address);
        }

        var b = address.GetAddressBytes();
        return (b[0], b[1]) is not ((0 or 10 or 127, _) or (172, >= 16 and <= 31) or (192, 168) or (169, 254) or (100, >= 64 and <= 127) or ( >= 224, _));
    }

    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false);
        await _renewing.ConfigureAwait(false);
        using var limit = new CancellationTokenSource(2000);
        await _map(0, limit.Token).ConfigureAwait(false);
        _closing.Dispose();
    }

    private static IEnumerable<(IPAddress Own, IPAddress Gateway)> Gateways()
    {
        foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (card.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            var properties = card.GetIPProperties();
            if (properties.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any)) is { } gateway
                && properties.UnicastAddresses.Select(a => a.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) is { } own)
            {
                yield return (own, gateway);
            }
        }
    }

    private async Task RenewAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(Lease / 3), _closing.Token).ConfigureAwait(false);
                await _map(Lease, _closing.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Se dejó de compartir.
        }
    }

    /// <summary>Un módem que contestó.</summary>
    private abstract class Box(IPAddress address)
    {
        public IPAddress Address { get; } = address;

        /// <param name="udp">Para lo directo; si no, para la web.</param>
        /// <param name="lease">Por cuántos segundos; 0 lo quita.</param>
        /// <returns>El puerto que quedó abierto; 0 si no quiso.</returns>
        public abstract Task<int> MapAsync(bool udp, int port, int outside, uint lease, CancellationToken token);
    }

    private sealed class Pmp(IPAddress address, IPAddress own, IPAddress gateway) : Box(address)
    {
        public static async Task<Box?> FindAsync(IPAddress own, IPAddress gateway, CancellationToken token) =>
            await AskAsync(own, gateway, [0, 0], 12, token).ConfigureAwait(false) is { } answer ? new Pmp(new IPAddress(answer.AsSpan(8, 4)), own, gateway) : null;

        public override async Task<int> MapAsync(bool udp, int port, int outside, uint lease, CancellationToken token)
        {
            var ask = new byte[12];
            ask[1] = udp ? (byte)1 : (byte)2;
            BinaryPrimitives.WriteUInt16BigEndian(ask.AsSpan(4), (ushort)port);
            BinaryPrimitives.WriteUInt16BigEndian(ask.AsSpan(6), (ushort)(lease == 0 ? 0 : outside));
            BinaryPrimitives.WriteUInt32BigEndian(ask.AsSpan(8), lease);
            return await AskAsync(own, gateway, ask, 16, token).ConfigureAwait(false) is { } answer ? BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(10)) : 0;
        }

        /// <returns>La respuesta, o <c>null</c> si no contestó o dijo que no.</returns>
        private static async Task<byte[]?> AskAsync(IPAddress own, IPAddress gateway, byte[] ask, int length, CancellationToken token)
        {
            try
            {
                using var socket = new UdpClient(new IPEndPoint(own, 0));
                socket.Connect(gateway, PmpPort);
                for (var wait = 250; wait <= 1000; wait *= 2)
                {
                    await socket.SendAsync(ask, token).ConfigureAwait(false);
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                    limit.CancelAfter(wait);
                    try
                    {
                        var answer = (await socket.ReceiveAsync(limit.Token).ConfigureAwait(false)).Buffer;
                        if (answer.Length >= length && answer[0] == 0 && answer[1] == 128 + ask[1])
                        {
                            return BinaryPrimitives.ReadUInt16BigEndian(answer.AsSpan(2)) == 0 ? answer : null;
                        }
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        // No llegó a tiempo: se vuelve a preguntar.
                    }
                }
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException)
            {
                // Este módem no lo entiende.
            }

            return null;
        }
    }

    private sealed class Upnp(IPAddress address, IPAddress own, Uri control, string service) : Box(address)
    {
        private static readonly string[] _kinds = ["urn:schemas-upnp-org:device:InternetGatewayDevice:1", "urn:schemas-upnp-org:device:InternetGatewayDevice:2", "urn:schemas-upnp-org:service:WANIPConnection:1", "urn:schemas-upnp-org:service:WANPPPConnection:1"];

        /// <summary>Al módem se le habla sin proxy y sin seguir a donde mande.</summary>
        private static readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = LongestAnswer };

        public static async Task<Box?> FindAsync(IPAddress own, IPAddress gateway, CancellationToken token)
        {
            foreach (var place in await SearchAsync(own, gateway, token).ConfigureAwait(false))
            {
                try
                {
                    var about = Parse(await _http.GetStringAsync(place, token).ConfigureAwait(false));
                    foreach (var service in about?.Descendants().Where(e => e.Name.LocalName == "service") ?? [])
                    {
                        var kind = Value(service, "serviceType");
                        if ((kind.Contains(":WANIPConnection:", StringComparison.Ordinal) || kind.Contains(":WANPPPConnection:", StringComparison.Ordinal))
                            && Uri.TryCreate(place, Value(service, "controlURL"), out var control) && control.Host == place.Host && control.Scheme == Uri.UriSchemeHttp
                            && (await CallAsync(control, kind, "GetExternalIPAddress", string.Empty, token).ConfigureAwait(false)).Answer is { } answer
                            && IPAddress.TryParse(Value(answer, "NewExternalIPAddress"), out var address) && address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            return new Upnp(address, own, control, kind);
                        }
                    }
                }
                catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
                {
                    // Se anunció y no contesta.
                }
            }

            return null;
        }

        public override async Task<int> MapAsync(bool udp, int port, int outside, uint lease, CancellationToken token)
        {
            try
            {
                var which = $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{outside}</NewExternalPort><NewProtocol>{(udp ? "UDP" : "TCP")}</NewProtocol>";
                if (lease == 0)
                {
                    return (await CallAsync(control, service, "DeletePortMapping", which, token).ConfigureAwait(false)).Answer is null ? 0 : outside;
                }

                var (answer, error) = await AddAsync(lease).ConfigureAwait(false);
                if (error == 725)
                {
                    // Solo sabe abrir sin fecha de fin: se quita al dejar de compartir.
                    (answer, _) = await AddAsync(0).ConfigureAwait(false);
                }

                return answer is null ? 0 : outside;

                Task<(XElement? Answer, int Error)> AddAsync(uint seconds) => CallAsync(control, service, "AddPortMapping",
                    $"{which}<NewInternalPort>{port}</NewInternalPort><NewInternalClient>{own}</NewInternalClient><NewEnabled>1</NewEnabled><NewPortMappingDescription>{Name}</NewPortMappingDescription><NewLeaseDuration>{seconds}</NewLeaseDuration>", token);
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
            {
                return 0;
            }
        }

        /// <summary>Pregunta en la red local quién es el módem. Solo se cree a la puerta de salida.</summary>
        private static async Task<List<Uri>> SearchAsync(IPAddress own, IPAddress gateway, CancellationToken token)
        {
            var places = new List<Uri>();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(1500);
            try
            {
                using var socket = new UdpClient(new IPEndPoint(own, 0));
                socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, own.GetAddressBytes());
                for (var again = 0; again < 2; again++)
                {
                    foreach (var kind in _kinds)
                    {
                        await socket.SendAsync(Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: {kind}\r\n\r\n"), Search, limit.Token).ConfigureAwait(false);
                    }
                }

                while (true)
                {
                    var got = await socket.ReceiveAsync(limit.Token).ConfigureAwait(false);
                    var line = Encoding.ASCII.GetString(got.Buffer).Split("\r\n").FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase));
                    if (got.RemoteEndPoint.Address.Equals(gateway) && Uri.TryCreate(line?["LOCATION:".Length..].Trim(), UriKind.Absolute, out var place)
                        && place.Scheme == Uri.UriSchemeHttp && place.Host == gateway.ToString() && !places.Contains(place))
                    {
                        places.Add(place);
                        limit.CancelAfter(200); // Ya contestó: solo falta lo que venga detrás.
                    }
                }
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException)
            {
                return places;
            }
        }

        private static async Task<(XElement? Answer, int Error)> CallAsync(Uri control, string service, string action, string arguments, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, control);
            request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{service}#{action}\"");
            request.Content = new StringContent($"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:{action} xmlns:u=\"{service}\">{arguments}</u:{action}></s:Body></s:Envelope>", Encoding.UTF8, "text/xml");
            using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
            var answer = Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            return response.IsSuccessStatusCode ? (answer, 0) : (null, answer is not null && int.TryParse(Value(answer, "errorCode"), NumberStyles.None, CultureInfo.InvariantCulture, out var error) ? error : -1);
        }

        private static XElement? Parse(string text)
        {
            try
            {
                using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                return XElement.Load(reader);
            }
            catch (XmlException)
            {
                return null;
            }
        }

        private static string Value(XElement within, string name) => within.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? string.Empty;
    }
}
