using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;

namespace TeXSync.Collaboration;

/// <summary>
/// Preguntar con qué dirección se nos ve desde internet (STUN, RFC 8489). Es una pregunta de 20 bytes al empezar; por ese servidor
/// no pasa nada del documento.
/// </summary>
internal static class Stun
{
    private const uint Cookie = 0x2112A442;
    private const int HeaderLength = 20;

    public static byte[] Ask()
    {
        var packet = new byte[HeaderLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet, 0x0001);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), Cookie);
        RandomNumberGenerator.Fill(packet.AsSpan(8));
        return packet;
    }

    /// <returns>La dirección, o <c>null</c> si el paquete no responde a <paramref name="asked"/>.</returns>
    public static IPEndPoint? Answer(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> asked)
    {
        if (packet.Length < HeaderLength || BinaryPrimitives.ReadUInt16BigEndian(packet) != 0x0101 || !packet[4..HeaderLength].SequenceEqual(asked[4..HeaderLength]))
        {
            return null;
        }

        for (var rest = packet[HeaderLength..]; rest.Length >= 4;)
        {
            var (kind, length) = (BinaryPrimitives.ReadUInt16BigEndian(rest), BinaryPrimitives.ReadUInt16BigEndian(rest[2..]));
            var padded = 4 + ((length + 3) & ~3);
            if (padded > rest.Length)
            {
                return null;
            }

            // XOR-MAPPED-ADDRESS, de IPv4: con IPv6 cada equipo ya sabe su dirección.
            if (kind == 0x0020 && length == 8 && rest[5] == 1)
            {
                Span<byte> address = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(address, BinaryPrimitives.ReadUInt32BigEndian(rest[8..]) ^ Cookie);
                return new IPEndPoint(new IPAddress(address), BinaryPrimitives.ReadUInt16BigEndian(rest[6..]) ^ (int)(Cookie >> 16));
            }

            rest = rest[padded..];
        }

        return null;
    }
}
