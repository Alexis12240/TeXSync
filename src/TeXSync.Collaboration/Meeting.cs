using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace TeXSync.Collaboration;

/// <summary>
/// La conexión directa entre equipos, cifrada de punta a punta, sin ningún servidor en medio. Las dos partes se mandan paquetes a
/// la vez para que sus módems las dejen pasar, y siguen intentando mientras no se cierre: tras un corte continúa sola.
/// Los avisos llegan de uno en uno, desde un hilo propio.
/// </summary>
internal sealed class Meeting : IAsyncDisposable
{
    /// <summary>Quién nos dice nuestra dirección. Si no contesta, solo se pierde esa dirección.</summary>
    private static readonly (string Host, int Port)[] _mirrors = [("stun.cloudflare.com", 3478), ("stun.l.google.com", 19302)];

    private readonly Socket _socket;
    private readonly ECDiffieHellman _own = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _key;
    private readonly ulong _run = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) | 1;
    private readonly List<Peer> _peers = [];
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly CancellationTokenSource _closing = new();
    private readonly Queue<Action> _news = [];
    private readonly byte[] _asked = Stun.Ask();
    private readonly TaskCompletionSource<IPEndPoint> _seenAs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly bool _open;
    private Task _work = Task.CompletedTask;

    /// <param name="open">Deja entrar a quien tenga el código, como hace quien invita.</param>
    public Meeting(bool open)
    {
        _open = open;
        _key = Public(_own);
        _socket = Open();
    }

    /// <summary>Si pregunta en internet con qué dirección se le ve; las pruebas no lo necesitan.</summary>
    internal static bool AsksMirrors { get; set; } = true;

    /// <summary>Alguien entró, volvió o se perdió su conexión.</summary>
    public event Action<Peer>? Changed;

    /// <summary>Un mensaje entero; de cada persona llegan todos y en orden.</summary>
    public event Action<Peer, byte[]>? Received;

    /// <summary>Lo último que se sabe de alguien; lo que se pierde no se repite.</summary>
    public event Action<Peer, byte[]>? Glimpsed;

    /// <summary>Empieza a escuchar y averigua el código para que otro llegue aquí.</summary>
    public async Task<string> StartAsync()
    {
        _work = Task.WhenAll(Task.Run(ListenAsync), Task.Run(WorkAsync));
        await AskMirrorsAsync().ConfigureAwait(false);
        return new Invitation(!_open, _key, Places()).ToString();
    }

    /// <summary>Busca a quien mandó ese código. Se puede llamar también con el código de respuesta.</summary>
    /// <returns><c>false</c> si el código no vale.</returns>
    public bool Meet(Invitation code)
    {
        lock (_gate)
        {
            if (_peers.Find(p => p.Key.AsSpan().SequenceEqual(code.Key)) is { } known)
            {
                known.Look(code.Places);
            }
            else if (Know(code.Key) is { } peer)
            {
                peer.Look(code.Places);
            }
            else
            {
                return false;
            }
        }

        _wake.Release();
        return true;
    }

    /// <summary>Manda un mensaje que tiene que llegar, aunque ahora no haya conexión.</summary>
    public void Send(Peer peer, ReadOnlySpan<byte> message)
    {
        lock (_gate)
        {
            peer.Stream.Send(message);
        }

        _wake.Release();
    }

    /// <summary>Manda algo que solo importa ahora, como dónde está la flechita.</summary>
    public void Glimpse(Peer peer, ReadOnlySpan<byte> message)
    {
        lock (_gate)
        {
            if (peer.Connected)
            {
                Post(peer, Kind.Glimpse, message, peer.Place!);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_closing.IsCancellationRequested)
            {
                return;
            }

            foreach (var peer in _peers)
            {
                if (peer.Connected)
                {
                    Post(peer, Kind.Bye, [], peer.Place!);
                }
            }

            _closing.Cancel();
        }

        _socket.Dispose();
        await _work.ConfigureAwait(false);
        _own.Dispose();
        foreach (var peer in _peers)
        {
            peer.Dispose();
        }

        _closing.Dispose();
        _wake.Dispose();
    }

    private static Socket Open()
    {
        var both = Socket.OSSupportsIPv6;
        var socket = new Socket(both ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        if (both)
        {
            socket.DualMode = true;
        }

        if (OperatingSystem.IsWindows())
        {
            // Sin esto, Windows corta la recepción cuando un equipo contesta que no hay nadie en un puerto (SIO_UDP_CONNRESET).
            socket.IOControl(unchecked((int)0x9800000C), [0, 0, 0, 0], null);
        }

        socket.Bind(new IPEndPoint(both ? IPAddress.IPv6Any : IPAddress.Any, 0));
        return socket;
    }

    private static byte[] Public(ECDiffieHellman key)
    {
        var point = key.ExportParameters(includePrivateParameters: false).Q;
        return [.. point.X!, .. point.Y!];
    }

    /// <summary>Pregunta a todos a la vez y se queda con el primero que conteste.</summary>
    private async Task AskMirrorsAsync()
    {
        if (!AsksMirrors)
        {
            return;
        }

        var asking = Task.WhenAll(_mirrors.Select(mirror => AskAsync(mirror.Host, mirror.Port)));
        await Task.WhenAny(_seenAs.Task, asking, Task.Delay(2000, _closing.Token)).ConfigureAwait(false);
    }

    private async Task AskAsync(string host, int port)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, _closing.Token).ConfigureAwait(false);
            for (var i = 0; i < 5 && addresses.Length > 0 && !_seenAs.Task.IsCompleted; i++)
            {
                Transmit(_asked, new IPEndPoint(addresses[0], port));
                await Task.Delay(300, _closing.Token).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is SocketException or OperationCanceledException)
        {
            // Sin internet todavía sirven las direcciones de la red local.
        }
    }

    /// <summary>Dónde se nos puede encontrar: las direcciones propias y la que se ve desde internet.</summary>
    private List<IPEndPoint> Places()
    {
        var port = ((IPEndPoint)_socket.LocalEndPoint!).Port;
        var places = new List<IPEndPoint>();
        if (_seenAs.Task.IsCompletedSuccessfully)
        {
            places.Add(_seenAs.Task.Result);
        }

        foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (card.OperationalStatus != OperationalStatus.Up || card.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            // Primero las tarjetas que salen a internet: las otras suelen ser de máquinas virtuales.
            var properties = card.GetIPProperties();
            var own = properties.UnicastAddresses.Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork || (Socket.OSSupportsIPv6 && a is { IsIPv6LinkLocal: false, IsIPv6UniqueLocal: false }))
                .Select(a => new IPEndPoint(a, port));
            places.InsertRange(properties.GatewayAddresses.Count > 0 ? 0 : places.Count, own);
        }

        // Sin ninguna red, al menos sirve entre dos ventanas del mismo equipo.
        return places.Count > 0 ? [.. places.Distinct()] : [new IPEndPoint(IPAddress.Loopback, port)];
    }

    private Peer? Know(ReadOnlySpan<byte> key)
    {
        try
        {
            using var theirs = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = key[..32].ToArray(), Y = key[32..].ToArray() },
            });
            var peer = new Peer(key.ToArray(), _own.DeriveKeyFromHash(theirs.PublicKey, HashAlgorithmName.SHA256), _run);
            _peers.Add(peer);
            return peer;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private async Task ListenAsync()
    {
        var buffer = GC.AllocateUninitializedArray<byte>(2048, pinned: true);
        var any = new IPEndPoint(_socket.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        while (!_closing.IsCancellationRequested)
        {
            try
            {
                var got = await _socket.ReceiveFromAsync(buffer, SocketFlags.None, any, _closing.Token).ConfigureAwait(false);
                Take(buffer.AsSpan(0, got.ReceivedBytes), (IPEndPoint)got.RemoteEndPoint);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // Un paquete que no se pudo recibir es un paquete perdido.
            }
        }
    }

    private void Take(ReadOnlySpan<byte> packet, IPEndPoint from)
    {
        if (packet.Length > 0 && packet[0] == 1)
        {
            if (Stun.Answer(packet, _asked) is { } seen)
            {
                _seenAs.TrySetResult(seen);
            }

            return;
        }

        lock (_gate)
        {
            var key = Peer.KeyOf(packet);
            Peer? peer = null, fresh = null;
            var newest = false;
            foreach (var known in _peers)
            {
                if (known.Sent(packet) || (key.Length > 0 && key.SequenceEqual(known.Key)))
                {
                    peer = known;
                }
            }

            if (peer is null && key.Length > 0 && _open && _peers.Count(p => !p.Left) < Peer.Most)
            {
                peer = fresh = Know(key);
            }

            ReadOnlySpan<byte> body = peer is null ? [] : peer.Open(packet, out newest);
            if (body.Length > 0)
            {
                Heard(peer!, body, newest, from);
            }
            else if (fresh is not null)
            {
                // Quien no sabe cifrar su primer paquete no tiene el código.
                _peers.Remove(fresh);
                fresh.Dispose();
            }
        }

        _wake.Release();
    }

    private void Heard(Peer peer, ReadOnlySpan<byte> body, bool newest, IPEndPoint from)
    {
        var now = Environment.TickCount64;
        var heardUs = BinaryPrimitives.ReadUInt32LittleEndian(body[1..]) == (uint)_run;
        if (newest)
        {
            peer.Place = from;
        }

        if (!heardUs)
        {
            // Aún no sabe que lo oímos: que lo sepa.
            Post(peer, Kind.Pong, [], from);
            return;
        }

        peer.Last = now;
        if (!peer.Connected)
        {
            peer.Connected = true;
            peer.Stream.Resume();
            _news.Enqueue(() => Changed?.Invoke(peer));
        }

        var content = body[Peer.BodyHeader..];
        switch ((Kind)body[0])
        {
            case Kind.Ping:
                Post(peer, Kind.Pong, [], from);
                break;
            case Kind.Part:
                foreach (var message in peer.Stream.Arrived(content))
                {
                    _news.Enqueue(() => Received?.Invoke(peer, message));
                }

                break;
            case Kind.Ack:
                peer.Stream.Acked(content, now);
                break;
            case Kind.Glimpse when newest:
                var glimpse = content.ToArray();
                _news.Enqueue(() => Glimpsed?.Invoke(peer, glimpse));
                break;
            case Kind.Bye:
                peer.Left = true;
                Lose(peer);
                break;
        }
    }

    private void Lose(Peer peer)
    {
        peer.Connected = false;
        peer.LostAt = Environment.TickCount64;
        _news.Enqueue(() => Changed?.Invoke(peer));
    }

    private async Task WorkAsync()
    {
        while (!_closing.IsCancellationRequested)
        {
            int wait;
            lock (_gate)
            {
                wait = Turn(Environment.TickCount64);
            }

            while (true)
            {
                Action? next;
                lock (_gate)
                {
                    _news.TryDequeue(out next);
                }

                if (next is null)
                {
                    break;
                }

                next();
            }

            try
            {
                await _wake.WaitAsync(wait, _closing.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Hace lo que toque con cada persona.</summary>
    /// <returns>En cuántos milisegundos volver, si no pasa nada antes.</returns>
    private int Turn(long now)
    {
        var wait = 1000;
        foreach (var peer in _peers)
        {
            if (peer.Connected && now - peer.Last > Peer.Silence)
            {
                Lose(peer);
            }

            if (peer.Connected)
            {
                if (peer.Stream.OwesAck)
                {
                    Post(peer, Kind.Ack, peer.Stream.Ack(), peer.Place!);
                }

                foreach (var part in peer.Stream.Due(now))
                {
                    Post(peer, Kind.Part, part, peer.Place!);
                }

                if (now - peer.Asked >= Peer.Pulse)
                {
                    peer.Asked = now;
                    Post(peer, Kind.Ping, [], peer.Place!);
                }

                wait = Math.Min(wait, peer.Stream.Busy ? 15 : 500);
            }
            else if (!peer.Left)
            {
                // Seguido al principio y tras un corte; después, de vez en cuando, mientras esto siga abierto.
                var pause = now - peer.LostAt < 30_000 ? 200 : 2000;
                if (now - peer.Asked >= pause)
                {
                    peer.Asked = now;
                    foreach (var place in peer.Places)
                    {
                        Post(peer, Kind.Ping, [], place);
                    }

                    if (peer.Place is { } last && !peer.Places.Contains(last))
                    {
                        Post(peer, Kind.Ping, [], last);
                    }
                }

                wait = Math.Min(wait, pause);
            }
        }

        return wait;
    }

    private void Post(Peer peer, Kind kind, ReadOnlySpan<byte> content, IPEndPoint to) =>
        Transmit(peer.Seal(kind, content, peer.Connected ? [] : _key), to);

    private void Transmit(ReadOnlySpan<byte> packet, IPEndPoint to)
    {
        try
        {
            _socket.SendTo(packet, SocketFlags.None, _socket.AddressFamily == AddressFamily.InterNetworkV6 && to.AddressFamily == AddressFamily.InterNetwork
                ? new IPEndPoint(to.Address.MapToIPv6(), to.Port) : to);
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            // Sin red en este momento: es lo mismo que un paquete perdido.
        }
    }
}
