using System.Security.Cryptography;

namespace TeXSync.Publishing;

/// <summary>
/// La clave de reserva: la que firma si se pierde el equipo con la principal. Vive en un archivo cifrado con una contraseña,
/// que se guarda fuera de ese equipo y del repositorio.
/// </summary>
public static class ReserveKey
{
    public const int ShortestPassword = 12;

    // Muchas vueltas para que probar contraseñas salga caro: quien publica solo espera un momento.
    private static readonly PbeParameters Protection = new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1_000_000);

    /// <summary>Crea la clave, la guarda cifrada y devuelve su parte pública. No sustituye un archivo que ya exista.</summary>
    /// <exception cref="ArgumentException">La contraseña es corta o el archivo quedaría en un repositorio.</exception>
    public static string Create(string path, ReadOnlySpan<char> password)
    {
        CheckPlace(path);
        if (password.Length < ShortestPassword)
        {
            throw new ArgumentException($"La contraseña tiene que tener al menos {ShortestPassword} caracteres.");
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using (var file = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
        {
            file.Write(key.ExportEncryptedPkcs8PrivateKeyPem(password, Protection));
        }

        // Se vuelve a abrir desde el disco: más vale saber ahora que no sirve.
        using var saved = Open(path, password);
        return PublicPart(key) == PublicPart(saved) ? PublicPart(saved) : throw new InvalidDataException("La clave no se guardó bien. Borra el archivo y vuelve a crearla.");
    }

    /// <exception cref="InvalidDataException">La contraseña no es, o el archivo está dañado.</exception>
    public static ECDsa Open(string path, ReadOnlySpan<char> password)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportFromEncryptedPem(File.ReadAllText(path), password);
            return key;
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            key.Dispose();
            throw new InvalidDataException("No se pudo abrir la clave de reserva: la contraseña no es esa o el archivo está dañado.", exception);
        }
    }

    public static string PublicPart(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    /// <summary>El repositorio es público: la clave no puede quedar donde un descuido la suba.</summary>
    public static void CheckPlace(string path)
    {
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(path)); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (Path.Exists(Path.Combine(folder, ".git")))
            {
                throw new ArgumentException($"Guárdala fuera de {folder}, que es un repositorio.");
            }
        }
    }
}
