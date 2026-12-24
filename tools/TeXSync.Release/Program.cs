// Publica una versión de TeXSync en su canal. Lo usa quien publica, en su equipo de Windows; los pasos están en docs/publicar.md.
//
//   clave                                                     crea la clave y enseña la parte pública
//   ofrecer <estable|preliminar> <instalador> <notas.txt> <salida.json>   firma lo que ofrece el canal
//   comprobar <estable|preliminar> <archivo.json>             comprueba la firma con las claves de la app
using System.Security.Cryptography;
using TeXSync.Distribution;

const string KeyName = "TeXSync.Canales.P256";

try
{
    switch (args)
    {
        case ["clave"]:
            using (var key = OpenKey(create: true))
            {
                Console.WriteLine("Pon esta línea en ChannelFile.PublicKeys:");
                Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
            }

            return 0;

        case ["ofrecer", var name, var installer, var notes, var output]:
            var channel = ChannelOf(name);

            // El instalador se llama como su versión: TeXSync-0.1.0.exe.
            if (!AppVersion.TryParse(Path.GetFileNameWithoutExtension(installer).Replace("TeXSync-", string.Empty, StringComparison.Ordinal), out var version))
            {
                throw new ArgumentException("El instalador se tiene que llamar TeXSync-<versión>.exe.");
            }

            await using (var file = File.OpenRead(installer))
            {
                var release = new Release(version.ToString(), DateOnly.FromDateTime(DateTime.UtcNow), [.. File.ReadAllLines(notes).Select(l => l.Trim().TrimStart('-', '*').Trim()).Where(l => l.Length > 0)],
                    new Uri($"{Release.Downloads}v{version}/{Path.GetFileName(installer)}"), file.Length, Convert.ToHexString(await SHA256.HashDataAsync(file)).ToLowerInvariant());
                using var signer = OpenKey(create: false);
                var signed = ChannelFile.Write(channel, release, signer);
                ChannelFile.Read(signed, channel, ChannelFile.PublicKeys); // Si la app no lo aceptaría, no se publica.
                await File.WriteAllBytesAsync(output, signed);
                Console.WriteLine($"El canal {name} ofrece TeXSync {version}. Sube {output} a la rama «actualizaciones» como {ChannelFile.Name(channel)}.json.");
            }

            return 0;

        case ["comprobar", var name, var path]:
            var offered = ChannelFile.Read(await File.ReadAllBytesAsync(path), ChannelOf(name), ChannelFile.PublicKeys);
            Console.WriteLine($"Bien firmado: TeXSync {offered.Version}, {offered.Size / 1048576.0:0.0} MB.");
            return 0;

        default:
            Console.Error.WriteLine("Uso: clave | ofrecer <canal> <instalador> <notas.txt> <salida.json> | comprobar <canal> <archivo.json>");
            return 2;
    }
}
catch (Exception exception) when (exception is InvalidDataException or IOException or ArgumentException or InvalidOperationException or CryptographicException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static UpdateChannel ChannelOf(string name) => name switch
{
    "estable" => UpdateChannel.Stable,
    "preliminar" => UpdateChannel.Preview,
    _ => throw new ArgumentException($"No hay un canal «{name}»: es estable o preliminar."),
};

// La clave vive en el almacén de Windows de quien publica y no se puede sacar de ahí: ni copiar, ni subir por error.
static ECDsaCng OpenKey(bool create)
{
    if (!OperatingSystem.IsWindows())
    {
        throw new InvalidOperationException("La clave está en el almacén de Windows: hay que publicar desde ahí.");
    }

    if (CngKey.Exists(KeyName))
    {
        return new ECDsaCng(CngKey.Open(KeyName));
    }

    return create
        ? new ECDsaCng(CngKey.Create(CngAlgorithm.ECDsaP256, KeyName, new CngKeyCreationParameters { ExportPolicy = CngExportPolicies.None, KeyUsage = CngKeyUsages.Signing }))
        : throw new InvalidOperationException("Este equipo no tiene la clave de TeXSync. Créala con «clave».");
}
