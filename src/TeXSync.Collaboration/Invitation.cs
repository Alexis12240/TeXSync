using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace TeXSync.Collaboration;

/// <summary>
/// El código que una persona le manda a otra para encontrarse: su clave pública y las direcciones donde escucha. Quien lo tiene
/// puede entrar, como con el enlace de una reunión: la clave no se manda por la red en ningún otro momento.
/// </summary>
/// <param name="Reply">Si responde a otro código, en vez de invitar.</param>
/// <param name="Key">El punto de la curva P-256: X y luego Y.</param>
/// <param name="Door">Su puerta web, para quien no puede llegar directo.</param>
internal sealed record Invitation(bool Reply, byte[] Key, IReadOnlyList<IPEndPoint> Places, Door? Door = null)
{
    public const int KeyLength = 64;
    private const byte Invites = 1;
    private const byte Replies = 2;
    private const int CheckLength = 2;

    /// <summary>En lugar del largo de una dirección, dice que lo que sigue es la puerta web.</summary>
    private const byte DoorMark = 1;
    private const int DoorLength = 5 + Door.PrintLength;

    /// <summary>Más direcciones solo alargan el código.</summary>
    private const int MostPlaces = 8;

    public override string ToString()
    {
        using var stream = new MemoryStream();
        stream.WriteByte(Reply ? Replies : Invites);
        stream.Write(Key);
        foreach (var place in Places.Take(MostPlaces))
        {
            var address = place.Address.GetAddressBytes();
            stream.WriteByte((byte)address.Length);
            stream.Write(address);
            stream.WriteByte((byte)(place.Port >> 8));
            stream.WriteByte((byte)place.Port);
        }

        if (Door is { } door)
        {
            stream.Write([DoorMark, (byte)(door.Port >> 8), (byte)door.Port, (byte)(door.Outside >> 8), (byte)door.Outside]);
            stream.Write(door.Print);
        }

        stream.Write(SHA256.HashData(stream.ToArray()).AsSpan(0, CheckLength));
        return Base64Url.EncodeToString(stream.ToArray());
    }

    /// <returns><c>null</c> si no es un código, o si se copió incompleto.</returns>
    public static Invitation? Read(string text)
    {
        var code = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        if (code.Length > 1000 || !Base64Url.IsValid(code))
        {
            return null;
        }

        var bytes = Base64Url.DecodeFromChars(code);
        if (bytes.Length < 1 + KeyLength + CheckLength || bytes[0] is not (Invites or Replies)
            || !SHA256.HashData(bytes.AsSpan(..^CheckLength)).AsSpan(0, CheckLength).SequenceEqual(bytes.AsSpan(^CheckLength..)))
        {
            return null;
        }

        var places = new List<IPEndPoint>();
        Door? door = null;
        for (var rest = bytes.AsSpan((1 + KeyLength)..^CheckLength); rest.Length > 0;)
        {
            int length = rest[0];
            if (length == DoorMark && rest.Length >= DoorLength)
            {
                door = new Door((rest[1] << 8) | rest[2], (rest[3] << 8) | rest[4], rest[5..DoorLength].ToArray());
                rest = rest[DoorLength..];
                continue;
            }

            if (length is not (4 or 16) || rest.Length < length + 3)
            {
                return null;
            }

            places.Add(new IPEndPoint(new IPAddress(rest.Slice(1, length)), (rest[length + 1] << 8) | rest[length + 2]));
            rest = rest[(length + 3)..];
        }

        return new Invitation(bytes[0] == Replies, bytes[1..(1 + KeyLength)], places, door);
    }
}
