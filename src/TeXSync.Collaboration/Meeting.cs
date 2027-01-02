using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace TeXSync.Collaboration;

/// <summary>
/// La conexión directa entre equipos, cifrada de punta a punta, sin ningún servidor en medio. Las dos partes se mandan paquetes a
/// la vez para que sus módems las dejen pasar, y siguen intentando mientras no se cierre: tras un corte continúa sola.
/// Si una red no deja pasar nada directo, quien entra llama a la puerta web de quien invitó (<see cref="WebDoor"/>), y vuelve al
/// camino directo en cuanto funciona. Los avisos llegan de uno en uno, desde un hilo propio.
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
    private WebDoor? _door;
    private List<IPEndPoint> _places = [];
    private Router? _router;
    private Task _work = Task.CompletedTask;
    private Task<string>? _starting;

    /// <param name="open">Deja entrar a quien tenga el código, como hace quien invita.</param>
    public Meeting(bool open)
    {
        _open = open;
        _key = Public(_own);
        _socket = Open();
    }

    /// <summary>Si pregunta en internet con qué dirección se le ve; las pruebas no lo necesitan.</summary>
    internal static bool AsksMirrors { get; set; } = true;

    /// <summary>Si le pide al módem que deje recibir conexiones; en las pruebas no hay módem.</summary>
    internal static bool AsksRouter { get; set; } = true;

    /// <summary>Solo para probar: como si la red no dejara pasar nada directo.</summary>
    internal bool OnlyWeb { get; set; }

    /// <summary>Si deja entrar a quien llegue ahora con el código; quien ya estaba vuelve siempre.</summary>
    public bool Admits { get; set; } = true;

    /// <summary>Si el módem abrió un puerto, así que se llega a la puerta web desde internet.</summary>
    public bool Reachable => _router is not null;

    /// <summary>Alguien entró, volvió o se perdió su conexión.</summary>
    public event Action<Peer>? Changed;

    /// <summary>Un mensaje entero; de cada persona llegan todos y en orden.</summary>
    public event Action<Peer, byte[]>? Received;

    /// <summary>Lo último que se sabe de alguien; lo que se pierde no se repite.</summary>
    public event Action<Peer, byte[]>? Glimpsed;

    /// <summary>Empieza a escuchar y averigua el código para que otro llegue aquí.</summary>
    /// <param name="door">Si además abre una puerta web, para quien está en una red que solo deja navegar.</param>
    public Task<string> StartAsync(bool door) => _starting = BeginAsync(door);

    private async Task<string> BeginAsync(bool door)
    {
        _work = Task.WhenAll(Task.Run(ListenAsync), Task.Run(WorkAsync));
        if (door && _open)
        {
            _door = await Task.Run(() => WebDoor.Open(TakeWeb, WebGone)).ConfigureAwait(false);
        }

        await Task.WhenAll(AskMirrorsAsync(), AskRouterAsync()).ConfigureAwait(false);
        var places = Places();
        if (_router is { } router)
        {
            var open = new IPEndPoint(router.Address, router.Direct > 0 ? router.Direct : ((IPEndPoint)_socket.LocalEndPoint!).Port);
            if (router.Direct > 0 ? !places.Contains(open) : !places.Exists(p => p.Address.Equals(router.Address)))
            {
                places.Insert(0, open);
            }
        }

        lock (_gate)
        {
            _places = places;
            foreach (var peer in _peers.Where(p => p is { Connected: true, ByWeb: true }))
            {
                TellWhere(peer);
            }
        }

        return new Invitation(!_open, _key, places, _door is { } opened ? new Door(opened.Port, _router?.Port ?? 0, opened.Print) : null).ToString();
    }

    /// <summary>Busca a quien mandó ese código. Se puede llamar también con el código de respuesta.</summary>
    /// <returns><c>false</c> si el código no vale.</returns>
    public bool Meet(Invitation code)
    {
        lock (_gate)
        {
            if (_peers.Find(p => p.Key.AsSpan().SequenceEqual(code.Key)) is { } known)
            {
                known.Look(code.Places, code.Door);
            }
            else if (Know(code.Key) is { } peer)
            {
                peer.Look(code.Places, code.Door);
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

    /// <summary>Se despide de alguien y no le vuelve a hacer caso.</summary>
    public void Dismiss(Peer peer, Farewell why)
    {
        lock (_gate)
        {
            if (peer.Left)
            {
                return;
            }

            if (peer.Place is { } place)
            {
                Post(peer, Kind.Bye, [(byte)why], place);
            }

            (peer.Left, peer.Why, peer.Connected) = (true, why, false);
            peer.Place?.Web?.CloseSoon();
            _news.Enqueue(() => Changed?.Invoke(peer));
        }

        _wake.Release();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_closing.IsCancellationRequested)
            {
                return;
            }

            SayGoodbye();
            _closing.Cancel();
        }

        // Lo que se estaba abriendo se termina de abrir para poder cerrarlo.
        if (_starting is { } starting)
        {
            await starting.ConfigureAwait(false);
        }

        // Una despedida perdida dejaría a los demás esperando: se repite, y así también sale antes de cerrar la puerta.
        for (var again = 0; again < 2 && _peers.Exists(p => p.Connected); again++)
        {
            await Task.Delay(50).ConfigureAwait(false);
            lock (_gate)
            {
                SayGoodbye();
            }
        }

        if (_peers.Exists(p => p is { Connected: true, ByWeb: true }))
        {
            await Task.Delay(50).ConfigureAwait(false);
        }

        _door?.Dispose();
        foreach (var peer in _peers)
        {
            peer.Place?.Web?.Dispose();
        }

        _socket.Dispose();
        await _work.ConfigureAwait(false);
        if (_router is { } router)
        {
            await router.DisposeAsync().ConfigureAwait(false);
        }

        _own.Dispose();
        foreach (var peer in _peers)
        {
            peer.Dispose();
        }

        _closing.Dispose();
        _wake.Dispose();
    }

    private void SayGoodbye()
    {
        foreach (var peer in _peers.Where(p => p.Connected))
        {
            Post(peer, Kind.Bye, [(byte)Farewell.Closed], peer.Place!);
        }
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

    /// <summary>El módem suele contestar en un segundo; si no, el código sale sin él.</summary>
    private async Task AskRouterAsync()
    {
        if (!AsksRouter || _door is not { } door)
        {
            return;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        limit.CancelAfter(6000);
        _router = await Router.OpenAsync(door.Port, ((IPEndPoint)_socket.LocalEndPoint!).Port, () => _seenAs.Task.IsCompletedSuccessfully ? _seenAs.Task.Result.Address : null, limit.Token).ConfigureAwait(false);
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
                if (!OnlyWeb)
                {
                    Take(buffer.AsSpan(0, got.ReceivedBytes), new Way((IPEndPoint)got.RemoteEndPoint));
                }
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

    private void TakeWeb(WebLink link, ReadOnlyMemory<byte> packet) => Take(packet.Span, new Way(link));

    /// <summary>Se cerró una conexión web: si alguien la usaba y también llega directo, sigue por ahí.</summary>
    private void WebGone(WebLink link)
    {
        lock (_gate)
        {
            if (_peers.Find(p => p.Place?.Web == link) is { Connected: true } peer)
            {
                if (peer.Direct.Way is { } direct && Environment.TickCount64 - peer.Direct.At < Peer.Silence)
                {
                    Move(peer, direct);
                }
                else
                {
                    Lose(peer);
                }
            }
        }

        _wake.Release();
    }

    private void Take(ReadOnlySpan<byte> packet, Way from)
    {
        if (from.Web is null && packet.Length > 0 && packet[0] == 1)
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

            if (peer is null && key.Length > 0 && _open)
            {
                peer = fresh = Know(key);
            }

            // Quien invita no dice su clave, que es el código: se le reconoce porque su paquete se puede descifrar.
            peer ??= _open ? null : _peers.Find(p => !p.Proven);

            ReadOnlySpan<byte> body = peer is null ? [] : peer.Open(packet, out newest);
            if (body.Length > 0)
            {
                Farewell? refused = fresh is null ? null : !Admits ? Farewell.Locked : _peers.Count(p => !p.Left) > Peer.Most ? Farewell.Full : null;
                if (refused is { } why)
                {
                    Post(peer!, Kind.Bye, [(byte)why], from);
                    Forget(peer!);
                }
                else
                {
                    from.Web?.Proven = true;
                    Heard(peer!, body, newest, from);
                }
            }
            else if (fresh is not null)
            {
                Forget(fresh); // Quien no sabe cifrar su primer paquete no tiene el código.
            }
        }

        _wake.Release();
    }

    private void Forget(Peer peer)
    {
        _peers.Remove(peer);
        peer.Dispose();
    }

    private void Heard(Peer peer, ReadOnlySpan<byte> body, bool newest, Way from)
    {
        var now = Environment.TickCount64;
        var heardUs = BinaryPrimitives.ReadUInt32LittleEndian(body[1..]) == (uint)_run;
        if (peer.Left)
        {
            // Lo que venía en camino ya no cuenta. Si pregunta, es que no se enteró.
            if (_open && (Kind)body[0] == Kind.Ping)
            {
                Post(peer, Kind.Bye, [(byte)peer.Why], from);
            }

            return;
        }

        if (from.Web is null)
        {
            peer.Direct = (from, now);
        }

        // Preguntar si un camino sirve no es mudarse a él: quien pregunta se muda cuando le contestan, y avisa.
        if (newest && (!peer.Connected || from.Like(peer.Place) || (Kind)body[0] != Kind.Ping))
        {
            Move(peer, from);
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
            TellWhere(peer);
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
                try
                {
                    foreach (var message in peer.Stream.Arrived(content))
                    {
                        _news.Enqueue(() => Received?.Invoke(peer, message));
                    }
                }
                catch (InvalidDataException)
                {
                    Dismiss(peer, Farewell.Removed); // No es un equipo de verdad; los demás siguen.
                }

                break;
            case Kind.Ack:
                peer.Stream.Acked(content, now);
                break;
            case Kind.Glimpse when newest:
                var glimpse = content.ToArray();
                _news.Enqueue(() => Glimpsed?.Invoke(peer, glimpse));
                break;
            case Kind.Where when Invitation.Read(Encoding.ASCII.GetString(content)) is { } where && where.Key.AsSpan().SequenceEqual(peer.Key):
                (peer.Places, peer.Probed) = (where.Places, 0);
                break;
            case Kind.Bye:
                (peer.Left, peer.Why) = (true, content.Length > 0 ? (Farewell)content[0] : Farewell.Closed);
                Lose(peer);
                break;
        }
    }

    /// <summary>Desde ahora se le habla por ahí.</summary>
    private void Move(Peer peer, Way way)
    {
        var before = peer.Place;
        peer.Place = way;
        if (!peer.Connected || way.Like(before))
        {
            return;
        }

        if (way.Web is null && peer.Door is not null)
        {
            Post(peer, Kind.Pong, [], way);
            before?.Web?.CloseSoon();
        }

        _news.Enqueue(() => Changed?.Invoke(peer));
    }

    private void Lose(Peer peer)
    {
        peer.Connected = false;
        peer.LostAt = Environment.TickCount64;

        // Una conexión web muda puede tardar minutos en enterarse de que se cortó: se llama otra vez.
        peer.Place?.Web?.Dispose();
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

                if (peer.ByWeb && now - peer.Probed >= Peer.Again)
                {
                    peer.Probed = now;
                    Probe(peer);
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
                    Probe(peer);
                    if (peer.Place is { } last && (last.Web is not null || !peer.Places.Contains(last.Address!)))
                    {
                        Post(peer, Kind.Ping, [], last);
                    }
                }

                if (peer is { Door: { } door, Dialing: false } && now >= peer.DialAfter)
                {
                    peer.Dialing = true;
                    _ = DialAsync(peer, door);
                }

                wait = Math.Min(wait, pause);
            }
        }

        return wait;
    }

    /// <summary>Por la web, quien entró le dice a quien invitó dónde buscarlo directo.</summary>
    private void TellWhere(Peer peer)
    {
        if (peer is { ByWeb: true, Door: not null } && _places.Count > 0)
        {
            Post(peer, Kind.Where, Encoding.ASCII.GetBytes(new Invitation(true, _key, _places).ToString()), peer.Place!);
        }
    }

    /// <summary>Pregunta en todas sus direcciones si llega directo.</summary>
    private void Probe(Peer peer)
    {
        foreach (var place in peer.Places)
        {
            Post(peer, Kind.Ping, [], new Way(place));
        }
    }

    /// <summary>Llama a la puerta web en todas las direcciones a la vez y se queda con la primera que abra.</summary>
    private async Task DialAsync(Peer peer, Door door)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        limit.CancelAfter(Peer.Dial);
        var calls = door.At(peer.Places).Select(p => WebLink.DialAsync(p, door.Print, limit.Token)).ToList();
        WebLink? link = null;
        while (calls.Count > 0)
        {
            var call = await Task.WhenAny(calls).ConfigureAwait(false);
            calls.Remove(call);
            if (await call.ConfigureAwait(false) is { } opened)
            {
                if (link is null)
                {
                    link = opened;
                    await limit.CancelAsync().ConfigureAwait(false);
                }
                else
                {
                    opened.Abandon();
                }
            }
        }

        var use = false;
        lock (_gate)
        {
            if (link is not null && !peer.Connected && !_closing.IsCancellationRequested)
            {
                use = true;
                peer.Place = new Way(link);
                Post(peer, Kind.Ping, [], peer.Place);
            }
        }

        if (use)
        {
            await link!.RunAsync(packet => TakeWeb(link, packet)).ConfigureAwait(false);
            WebGone(link);
        }
        else
        {
            link?.Abandon();
        }

        lock (_gate)
        {
            (peer.Dialing, peer.DialAfter) = (false, Environment.TickCount64 + 500);
        }
    }

    private void Post(Peer peer, Kind kind, ReadOnlySpan<byte> content, Way to)
    {
        var packet = peer.Seal(kind, content, _open || peer.Connected ? [] : _key);
        if (to.Web is { } web)
        {
            web.Send(packet, onlyNow: kind == Kind.Glimpse);
        }
        else if (!OnlyWeb)
        {
            Transmit(packet, to.Address!);
        }
    }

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
