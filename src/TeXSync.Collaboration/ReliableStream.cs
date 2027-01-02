using System.Buffers.Binary;

namespace TeXSync.Collaboration;

/// <summary>
/// Mensajes que llegan todos, enteros y en orden sobre paquetes que se pueden perder, repetir o desordenar. No envía ni recibe:
/// dice qué paquetes mandar y a qué hora volver a mirar. Con un corte se queda como estaba y sigue donde iba.
/// </summary>
internal sealed class ReliableStream
{
    /// <summary>Lo que cabe en un paquete por cualquier red, con el resto de lo que lleva.</summary>
    private const int PartLength = 1100;

    /// <summary>Número y si es el último trozo del mensaje.</summary>
    private const int HeaderLength = 5;
    private const int MostAhead = 512;
    private const int MostMessage = 256 * 1024 * 1024;

    private readonly Queue<byte[]> _waiting = [];
    private readonly SortedDictionary<uint, Part> _flying = [];
    private readonly Dictionary<uint, byte[]> _early = [];
    private readonly List<byte[]> _message = [];
    private uint _next;
    private uint _expected;
    private int _messageLength;
    private double _window = 16;
    private double _threshold = MostAhead;
    private double _smooth;
    private double _spread;
    private uint _recovered;

    /// <summary>Si hay algo sin confirmar o por mandar.</summary>
    public bool Busy => _flying.Count > 0 || _waiting.Count > 0;

    /// <summary>Si llegó algo que aún no se confirma.</summary>
    public bool OwesAck { get; private set; }

    /// <summary>Cuánto esperar una confirmación, en milisegundos, según lo que tarda la red.</summary>
    private double Patience => _smooth == 0 ? 500 : Math.Clamp(_smooth + (4 * _spread), 60, 3000);

    public void Send(ReadOnlySpan<byte> message)
    {
        do
        {
            var length = Math.Min(PartLength, message.Length);
            var part = new byte[HeaderLength + length];
            part[4] = length == message.Length ? (byte)1 : (byte)0;
            message[..length].CopyTo(part.AsSpan(HeaderLength));
            _waiting.Enqueue(part);
            message = message[length..];
        }
        while (message.Length > 0);
    }

    /// <summary>Lo que toca mandar ahora: lo que se perdió y lo nuevo que quepa.</summary>
    public List<byte[]> Due(long now)
    {
        var due = new List<byte[]>();
        foreach (var (number, part) in _flying)
        {
            var late = now - part.Sent > Patience * Math.Min(8, 1 << part.Again);
            if (!late && part.Passed < 3)
            {
                continue;
            }

            if (due.Count >= _window)
            {
                break;
            }

            // Una pérdida por ventana frena una sola vez.
            if (number >= _recovered)
            {
                _threshold = Math.Max(4, _window / 2);
                _window = late ? 4 : _threshold;
                _recovered = _next;
            }

            (part.Sent, part.Again, part.Passed) = (now, part.Again + 1, 0);
            due.Add(part.Bytes);
        }

        while (_waiting.Count > 0 && _flying.Count < _window)
        {
            var bytes = _waiting.Dequeue();
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, _next);
            _flying.Add(_next++, new Part(bytes) { Sent = now });
            due.Add(bytes);
        }

        return due;
    }

    /// <summary>Tras un corte: lo que iba en camino se da por perdido y se manda ya.</summary>
    public void Resume()
    {
        foreach (var part in _flying.Values)
        {
            (part.Sent, part.Again) = (long.MinValue / 2, 1);
        }
    }

    /// <summary>Hasta dónde se tiene todo, y cuáles de los 64 siguientes.</summary>
    public byte[] Ack()
    {
        OwesAck = false;
        var ack = new byte[12];
        var later = 0UL;
        foreach (var number in _early.Keys)
        {
            if (number - _expected is > 0 and <= 64 and var ahead)
            {
                later |= 1UL << (int)(ahead - 1);
            }
        }

        BinaryPrimitives.WriteUInt32LittleEndian(ack, _expected);
        BinaryPrimitives.WriteUInt64LittleEndian(ack.AsSpan(4), later);
        return ack;
    }

    public void Acked(ReadOnlySpan<byte> ack, long now)
    {
        if (ack.Length != 12)
        {
            return;
        }

        var (until, later) = (BinaryPrimitives.ReadUInt32LittleEndian(ack), BinaryPrimitives.ReadUInt64LittleEndian(ack[4..]));
        var done = new List<uint>();
        foreach (var (number, part) in _flying)
        {
            if (number < until || (number > until && number - until <= 64 && (later & (1UL << (int)(number - until - 1))) != 0))
            {
                done.Add(number);
                if (part.Again == 0)
                {
                    Took(now - part.Sent);
                }
            }
        }

        if (done.Count == 0)
        {
            return;
        }

        var last = done[^1];
        foreach (var number in done)
        {
            _flying.Remove(number);
            _window = Math.Min(MostAhead, _window + (_window < _threshold ? 1 : 1 / _window));
        }

        foreach (var (number, part) in _flying)
        {
            if (number > last)
            {
                break;
            }

            part.Passed++;
        }
    }

    /// <returns>Los mensajes que con este paquete ya están enteros.</returns>
    public List<byte[]> Arrived(ReadOnlySpan<byte> packet)
    {
        var ready = new List<byte[]>();
        if (packet.Length < HeaderLength)
        {
            return ready;
        }

        OwesAck = true;
        var number = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        if (number - _expected >= MostAhead * 2)
        {
            return ready;
        }

        _early.TryAdd(number, packet[4..].ToArray());
        while (_early.Remove(_expected, out var part))
        {
            _expected++;
            _message.Add(part);
            _messageLength += part.Length - 1;
            if (_messageLength > MostMessage)
            {
                throw new InvalidDataException("llegó un mensaje demasiado grande.");
            }

            if (part[0] == 0)
            {
                continue;
            }

            var message = new byte[_messageLength];
            var rest = message.AsSpan();
            foreach (var piece in _message)
            {
                piece.AsSpan(1).CopyTo(rest);
                rest = rest[(piece.Length - 1)..];
            }

            _message.Clear();
            _messageLength = 0;
            ready.Add(message);
        }

        return ready;
    }

    private void Took(long time)
    {
        if (_smooth == 0)
        {
            (_smooth, _spread) = (Math.Max(1, time), time / 2.0);
            return;
        }

        _spread += (Math.Abs(time - _smooth) - _spread) / 4;
        _smooth += (time - _smooth) / 8;
    }

    private sealed class Part(byte[] bytes)
    {
        public readonly byte[] Bytes = bytes;
        public long Sent;
        public int Again;

        /// <summary>Cuántas confirmaciones hablaron de paquetes posteriores.</summary>
        public int Passed;
    }
}
