using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;

namespace TeXSync.Collaboration;

/// <summary>Lo que lleva un paquete por dentro.</summary>
internal enum Kind : byte
{
    Ping,
    Pong,
    Part,
    Ack,
    Glimpse,
    Bye,

    /// <summary>Por la web, quien entró dice sus direcciones: así los dos se buscan directo a la vez.</summary>
    Where,
}

/// <summary>Por qué se acabó; va en la despedida.</summary>
internal enum Farewell : byte
{
    /// <summary>Quien se despide cerró.</summary>
    Closed,

    /// <summary>Quien invitó sacó a esta persona.</summary>
    Removed,

    /// <summary>Quien invitó ya no deja entrar a nadie más.</summary>
    Locked,

    /// <summary>No cabe nadie más.</summary>
    Full,
}

/// <summary>
/// Otra persona de la reunión y lo que hace falta para hablar con su equipo. Cada paquete va cifrado con AES-256-GCM; la clave sale
/// de las dos claves públicas (ECDH) y del número de quien manda, y nunca se repite un contador.
/// </summary>
internal sealed class Peer(byte[] key, byte[] secret, ulong run) : IDisposable
{
    /// <summary>Más personas a la vez ya no son un equipo editando: es alguien probando códigos.</summary>
    public const int Most = 16;

    /// <summary>Cada cuánto se pregunta si sigue ahí, y tras cuánto silencio se da por perdida la conexión, en milisegundos.</summary>
    public const int Pulse = 1500;
    public const int Silence = 5000;

    /// <summary>Cuánto se intenta directo antes de llamar por la web, cuánto se espera a que abran, y cada cuánto se prueba lo directo estando en ella.</summary>
    public const int Headstart = 2000;
    public const int Dial = 8000;
    public const int Again = 3000;

    /// <summary>Qué es y a quién se ha oído.</summary>
    public const int BodyHeader = 5;
    private const int TagLength = 16;
    private const int HeaderLength = 17;
    private const byte Plain = 0x74;
    private const byte WithKey = 0x75;

    private readonly AesGcm _mine = Cipher(secret, run);
    private AesGcm? _theirs;
    private ulong _theirRun;
    private ulong _counter;
    private ulong _newest;
    private ulong _recent;

    public byte[] Key { get; } = key;

    public ReliableStream Stream { get; } = new();

    /// <summary>Dónde se le busca directo.</summary>
    public IReadOnlyList<IPEndPoint> Places { get; set; } = [];

    /// <summary>De dónde llegó lo último: ahí se le contesta, aunque cambie de red.</summary>
    public Way? Place { get; set; }

    /// <summary>Lo último que llegó directo, y cuándo.</summary>
    public (Way? Way, long At) Direct { get; set; }

    /// <summary>La puerta web de quien invitó.</summary>
    public Door? Door { get; private set; }

    /// <summary>Si se está llamando a esa puerta, y cuándo se puede volver a llamar.</summary>
    public bool Dialing { get; set; }

    public long DialAfter { get; set; }

    /// <summary>Cuándo se probó por última vez el camino directo estando en la web.</summary>
    public long Probed { get; set; }

    /// <summary>Si va por la web y no directo.</summary>
    public bool ByWeb => Place?.Web is not null;

    /// <summary>Si se han oído los dos.</summary>
    public bool Connected { get; set; }

    /// <summary>Si se despidió, o se le despidió.</summary>
    public bool Left { get; set; }

    /// <summary>Por qué se acabó.</summary>
    public Farewell Why { get; set; }

    public long Last { get; set; }

    public long Asked { get; set; }

    public long LostAt { get; set; } = Environment.TickCount64;

    /// <summary>Si alguna vez demostró tener el código.</summary>
    public bool Proven => _theirs is not null;

    /// <summary>Si ese paquete es de esta persona.</summary>
    public bool Sent(ReadOnlySpan<byte> packet) => Proven && packet.Length > HeaderLength && BinaryPrimitives.ReadUInt64LittleEndian(packet[1..]) == _theirRun;

    /// <summary>La clave pública de quien manda, si el paquete la lleva.</summary>
    public static ReadOnlySpan<byte> KeyOf(ReadOnlySpan<byte> packet) =>
        packet.Length > HeaderLength + Invitation.KeyLength && packet[0] == WithKey ? packet.Slice(HeaderLength, Invitation.KeyLength) : [];

    public void Look(IReadOnlyList<IPEndPoint> places, Door? door)
    {
        var now = Environment.TickCount64;
        (Places, Door, LostAt, Asked, DialAfter) = (places, door, now, 0, now + Headstart);
    }

    /// <param name="own">La clave propia, mientras la otra parte pueda no conocerla. Va a la vista de toda la red: la de quien invita es el código y nunca se manda.</param>
    public byte[] Seal(Kind kind, ReadOnlySpan<byte> content, ReadOnlySpan<byte> own)
    {
        var start = HeaderLength + own.Length;
        var packet = new byte[start + BodyHeader + content.Length + TagLength];
        packet[0] = own.Length > 0 ? WithKey : Plain;
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(1), run);
        BinaryPrimitives.WriteUInt64LittleEndian(packet.AsSpan(9), ++_counter);
        own.CopyTo(packet.AsSpan(HeaderLength));
        var body = packet.AsSpan(start, BodyHeader + content.Length);
        body[0] = (byte)kind;
        BinaryPrimitives.WriteUInt32LittleEndian(body[1..], (uint)_theirRun);
        content.CopyTo(body[BodyHeader..]);
        _mine.Encrypt(Nonce(_counter), body, body, packet.AsSpan(^TagLength), packet.AsSpan(0, start));
        return packet;
    }

    /// <returns>Lo que llevaba; vacío si no es de esta persona, está alterado o ya había llegado.</returns>
    public ReadOnlySpan<byte> Open(ReadOnlySpan<byte> packet, out bool newest)
    {
        newest = false;
        var start = HeaderLength + KeyOf(packet).Length;
        if (packet.Length < start + BodyHeader + TagLength || packet[0] is not (Plain or WithKey))
        {
            return [];
        }

        var from = BinaryPrimitives.ReadUInt64LittleEndian(packet[1..]);
        var counter = BinaryPrimitives.ReadUInt64LittleEndian(packet[9..]);
        if (from == run || (Proven && from != _theirRun) || Repeated(counter))
        {
            return [];
        }

        var cipher = _theirs ?? Cipher(secret, from);
        var body = new byte[packet.Length - start - TagLength];
        try
        {
            cipher.Decrypt(Nonce(counter), packet[start..^TagLength], packet[^TagLength..], body, packet[..start]);
        }
        catch (AuthenticationTagMismatchException)
        {
            if (_theirs is null)
            {
                cipher.Dispose();
            }

            return [];
        }

        (_theirs, _theirRun) = (cipher, from);
        newest = counter > _newest;
        if (newest)
        {
            _recent = counter - _newest < 64 ? (_recent << (int)(counter - _newest)) | 1 : 1;
            _newest = counter;
        }
        else
        {
            _recent |= 1UL << (int)(_newest - counter);
        }

        return body;
    }

    public void Dispose()
    {
        _mine.Dispose();
        _theirs?.Dispose();
    }

    private bool Repeated(ulong counter) => counter <= _newest && (_newest - counter >= 64 || (_recent & (1UL << (int)(_newest - counter))) != 0);

    private static AesGcm Cipher(byte[] secret, ulong run) =>
        new(HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, BitConverter.GetBytes(run), "TeXSync 1"u8.ToArray()), TagLength);

    private static byte[] Nonce(ulong counter)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64LittleEndian(nonce, counter);
        return nonce;
    }
}
