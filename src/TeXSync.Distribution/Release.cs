using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TeXSync.Distribution;

/// <summary>De dónde llegan las versiones nuevas.</summary>
public enum UpdateChannel
{
    /// <summary>Solo versiones terminadas.</summary>
    Stable,

    /// <summary>También las de prueba, que salen antes y pueden fallar.</summary>
    Preview,
}

/// <summary>Una versión publicada, con lo necesario para descargar su instalador y saber que es el bueno.</summary>
/// <param name="Notes">Qué cambia, en líneas de texto.</param>
/// <param name="Sha256">La huella del instalador, en hexadecimal.</param>
public sealed record Release(string Version, DateOnly Published, string[] Notes, Uri Installer, long Size, string Sha256)
{
    /// <summary>Donde tienen que estar los instaladores; de otro sitio no se descargan.</summary>
    public const string Downloads = "https://github.com/Alexis12240/TeXSync/releases/download/";

    [JsonIgnore]
    public AppVersion Number => AppVersion.TryParse(Version, out var version) ? version : throw new InvalidDataException("La versión no es válida.");

    /// <summary>La página de esta versión, con todas sus notas.</summary>
    [JsonIgnore]
    public Uri Page => new($"https://github.com/Alexis12240/TeXSync/releases/tag/v{Version}");

    internal void Check(UpdateChannel channel)
    {
        if (!AppVersion.TryParse(Version, out var version) || (version.IsPreview && channel == UpdateChannel.Stable)
            || !Installer.AbsoluteUri.StartsWith(Downloads, StringComparison.Ordinal) || Size is <= 0 or > 1L << 31
            || Sha256.Length != 64 || !Sha256.All(char.IsAsciiHexDigit) || Notes is null)
        {
            throw new InvalidDataException("La versión del canal no es válida.");
        }
    }
}

/// <summary>
/// El archivo de un canal: qué versión ofrece, firmada. El instalador no va firmado para Windows, así que esta firma es la que
/// dice que viene de TeXSync: aunque alguien cambiara el archivo o el instalador en GitHub, no se instalaría.
/// </summary>
public static class ChannelFile
{
    /// <summary>
    /// Las claves públicas que se aceptan, en base 64. Las crea <c>TeXSync.Release clave</c>.
    /// Para cambiar de clave se publica antes una versión que acepte las dos.
    /// </summary>
    public static readonly string[] PublicKeys =
    [
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEE/MGqh5ln5gsgahIEXYizCe3hnthoB19mSS+WTbpwR46NgiPWCfW7XjubdZeQSiUMKBDY6HhlQUi1oossaI7uA==", // La principal.
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE8t5T2Gxlyj2e9lAY3eCniZw5iOJLOTfiK89omgJ8JfT0edhYMbYh7DrVibX+0FW/E4guB9qJJTrSZn1CFlS4Kg==", // La de reserva.
    ];

    public static Uri Address(UpdateChannel channel) => new($"https://raw.githubusercontent.com/Alexis12240/TeXSync/actualizaciones/{Name(channel)}.json");

    public static string Name(UpdateChannel channel) => channel == UpdateChannel.Stable ? "estable" : "preliminar";

    public static byte[] Write(UpdateChannel channel, Release release, ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(key);
        release.Check(channel);
        var content = JsonSerializer.SerializeToUtf8Bytes(new ChannelContent("TeXSync", channel, release), ChannelJson.Default.ChannelContent);
        return JsonSerializer.SerializeToUtf8Bytes(new SignedChannel(content, key.SignData(content, HashAlgorithmName.SHA256)), ChannelJson.Default.SignedChannel);
    }

    /// <summary>Comprueba la firma antes de mirar el contenido.</summary>
    /// <exception cref="InvalidDataException">No está bien escrito, no lo firmó TeXSync o es de otro canal.</exception>
    public static Release Read(ReadOnlySpan<byte> file, UpdateChannel channel, IEnumerable<string> publicKeys)
    {
        try
        {
            var signed = JsonSerializer.Deserialize(file, ChannelJson.Default.SignedChannel);
            if (signed is not { Content: not null, Signature: not null } || !publicKeys.Any(key => IsSignedBy(signed, key)))
            {
                throw new InvalidDataException("La firma del canal no es de TeXSync.");
            }

            var content = JsonSerializer.Deserialize(signed.Content, ChannelJson.Default.ChannelContent);
            if (content is not { Product: "TeXSync", Release: { } release } || content.Channel != channel)
            {
                throw new InvalidDataException("El archivo es de otro canal.");
            }

            release.Check(channel);
            return release;
        }
        catch (Exception exception) when (exception is JsonException or CryptographicException or FormatException or NullReferenceException)
        {
            throw new InvalidDataException("El archivo del canal está dañado.", exception);
        }
    }

    private static bool IsSignedBy(SignedChannel signed, string key)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
        return ecdsa.VerifyData(signed.Content, signed.Signature, HashAlgorithmName.SHA256);
    }
}

internal sealed record SignedChannel(byte[] Content, byte[] Signature);

internal sealed record ChannelContent(string Product, UpdateChannel Channel, Release Release);

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(SignedChannel))]
[JsonSerializable(typeof(ChannelContent))]
internal sealed partial class ChannelJson : JsonSerializerContext;
