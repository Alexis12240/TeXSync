using System.Text;

namespace TeXSync.Collaboration;

/// <summary>
/// Lo que una copia hizo. Si escribe, <paramref name="Left"/> y <paramref name="Right"/> son los caracteres entre los que nace
/// <paramref name="Text"/>, y ocupa un número por carácter. Si borra, <paramref name="Left"/> es el primero de
/// <paramref name="Erased"/> caracteres seguidos de una misma copia, y ocupa un número.
/// </summary>
internal sealed record Change(CharId Id, CharId Left, CharId Right, ReadOnlyMemory<char> Text, int Erased)
{
    /// <summary>El número que sigue al último que ocupa.</summary>
    public uint End => Id.Number + (Erased > 0 ? 1 : (uint)Text.Length);

    /// <summary>Lo mismo sin los primeros <paramref name="skip"/> caracteres, que la otra copia ya tiene.</summary>
    public Change From(int skip) => this with { Id = Id.Plus(skip), Left = Id.Plus(skip - 1), Text = Text[skip..] };
}

/// <summary>Los cambios como bytes. Lo recibido viene de la red: nada se da por bueno sin comprobarlo.</summary>
internal static class ChangeCode
{
    private const byte Version = 1;
    private const int MostPeers = 10_000;

    public static byte[] Write(IReadOnlyList<Change> changes)
    {
        var peers = new Dictionary<ulong, int>();
        foreach (var change in changes)
        {
            foreach (var peer in (ReadOnlySpan<ulong>)[change.Id.Peer, change.Left.Peer, change.Right.Peer])
            {
                if (peer != 0)
                {
                    peers.TryAdd(peer, peers.Count + 1);
                }
            }
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(Version);
        writer.Write7BitEncodedInt(peers.Count);
        foreach (var peer in peers.Keys)
        {
            writer.Write(peer);
        }

        writer.Write7BitEncodedInt(changes.Count);
        foreach (var change in changes)
        {
            Name(change.Id);
            writer.Write7BitEncodedInt(change.Erased);
            Name(change.Left);
            if (change.Erased > 0)
            {
                continue;
            }

            Name(change.Right);
            var text = change.Text.Span;
            if (Whole(text))
            {
                writer.Write7BitEncodedInt(Encoding.UTF8.GetByteCount(text) << 1);
                writer.Write(text);
            }
            else
            {
                // Medio emoji suelto no cabe en UTF-8.
                writer.Write7BitEncodedInt((text.Length << 1) | 1);
                foreach (var letter in text)
                {
                    writer.Write((ushort)letter);
                }
            }
        }

        return stream.ToArray();

        void Name(CharId id)
        {
            writer.Write7BitEncodedInt(id.Peer == 0 ? 0 : peers[id.Peer]);
            if (id.Peer != 0)
            {
                writer.Write7BitEncodedInt((int)id.Number);
            }
        }
    }

    public static List<Change> Read(ReadOnlySpan<byte> bytes)
    {
        using var stream = new MemoryStream(bytes.ToArray());
        using var reader = new BinaryReader(stream);
        try
        {
            if (reader.ReadByte() != Version)
            {
                throw new InvalidDataException("lo mandó una versión de TeXSync que no se entiende con esta.");
            }

            var peers = new ulong[Count(MostPeers, 8)];
            for (var i = 0; i < peers.Length; i++)
            {
                peers[i] = reader.ReadUInt64();
                if (peers[i] == 0)
                {
                    throw Bad();
                }
            }

            var changes = new List<Change>();
            for (var left = Count(int.MaxValue, 4); left > 0; left--)
            {
                var id = Name();
                var erased = reader.Read7BitEncodedInt();
                var start = Name();
                if (id == CharId.None || id.Number == int.MaxValue || erased < 0 || (erased > 0 && start == CharId.None))
                {
                    throw Bad();
                }

                if (erased > 0)
                {
                    changes.Add(new Change(id, start, CharId.None, default, erased));
                    continue;
                }

                var end = Name();
                var size = reader.Read7BitEncodedInt();
                var count = size >> 1;
                if (count <= 0 || (long)count * ((size & 1) + 1) > stream.Length - stream.Position)
                {
                    throw Bad();
                }

                var text = (size & 1) == 0 ? Encoding.UTF8.GetString(reader.ReadBytes(count)) : string.Create(count, reader, static (span, reader) =>
                {
                    foreach (ref var letter in span)
                    {
                        letter = (char)reader.ReadUInt16();
                    }
                });
                if ((long)id.Number + text.Length > int.MaxValue)
                {
                    throw Bad();
                }

                changes.Add(new Change(id, start, end, text.AsMemory(), 0));
            }

            return stream.Position == stream.Length ? changes : throw Bad();

            CharId Name()
            {
                var peer = reader.Read7BitEncodedInt();
                if (peer == 0)
                {
                    return CharId.None;
                }

                var number = peer > 0 && peer <= peers.Length ? reader.Read7BitEncodedInt() : -1;
                return number >= 0 ? new CharId(peers[peer - 1], (uint)number) : throw Bad();
            }

            // Cuántos vienen, sin creer un número que no cabe en lo que queda.
            int Count(int most, int size) => reader.Read7BitEncodedInt() is >= 0 and var count && count <= most && (long)count * size <= stream.Length - stream.Position ? count : throw Bad();
        }
        catch (Exception exception) when (exception is EndOfStreamException or FormatException)
        {
            throw Bad();
        }
    }

    /// <summary>Si no lleva medio emoji suelto.</summary>
    private static bool Whole(ReadOnlySpan<char> text)
    {
        while (text.IndexOfAnyInRange('\uD800', '\uDFFF') is >= 0 and var at)
        {
            if (at + 1 == text.Length || !char.IsSurrogatePair(text[at], text[at + 1]))
            {
                return false;
            }

            text = text[(at + 2)..];
        }

        return true;
    }

    private static InvalidDataException Bad() => new("un cambio llegó dañado.");
}
