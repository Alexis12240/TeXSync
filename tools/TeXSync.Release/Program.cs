// Publica una versión de TeXSync en su canal. Lo usa quien publica, en su equipo de Windows; los pasos están en docs/publicar.md.
//
//   clave                                                     crea la clave y enseña la parte pública
//   reserva crear <archivo.pem>                               crea la clave de reserva, cifrada con una contraseña
//   reserva comprobar <archivo.pem>                           comprueba que se abre y que la app la acepta
//   ofrecer <estable|preliminar> <instalador> <notas.txt> <salida.json> [reserva.pem]   firma lo que ofrece el canal
//   comprobar <estable|preliminar> <archivo.json>             comprueba la firma con las claves de la app
using System.Security.Cryptography;
using TeXSync.Distribution;
using TeXSync.Publishing;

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

        case ["reserva", "crear", var path]:
            ReserveKey.CheckPlace(path);
            if (File.Exists(path))
            {
                throw new IOException("Ese archivo ya existe y no se toca. Elige otro nombre.");
            }

            var chosen = AskPassword($"Contraseña nueva, de {ReserveKey.ShortestPassword} caracteres o más: ");
            if (AskPassword("Otra vez: ") != chosen)
            {
                throw new ArgumentException("Las contraseñas no coinciden. No se creó nada.");
            }

            var publicPart = ReserveKey.Create(path, chosen);
            Console.WriteLine($"La clave de reserva quedó en {Path.GetFullPath(path)}.");
            Console.WriteLine("Llévala a otro sitio, como una memoria USB. Sin la contraseña no sirve, y nadie la puede recuperar.");
            Console.WriteLine("Añade esta línea a ChannelFile.PublicKeys. Es la parte pública y se puede compartir:");
            Console.WriteLine(publicPart);
            return 0;

        case ["reserva", "comprobar", var path]:
            using (var key = ReserveKey.Open(path, AskPassword("Contraseña: ")))
            {
                var accepted = ChannelFile.PublicKeys.Contains(ReserveKey.PublicPart(key));
                Console.WriteLine(accepted ? "Se abre bien y la app la acepta." : "Se abre bien, pero esta versión de la app aún no la acepta:");
                if (!accepted)
                {
                    Console.WriteLine(ReserveKey.PublicPart(key));
                }
            }

            return 0;

        case ["ofrecer", var name, var installer, var notes, var output, .. { Length: <= 1 } reserve]:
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
                using ECDsa signer = reserve is [var saved] ? ReserveKey.Open(saved, AskPassword("Contraseña de la clave de reserva: ")) : OpenKey(create: false);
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
            Console.Error.WriteLine("Uso: clave | reserva crear <archivo.pem> | reserva comprobar <archivo.pem> | ofrecer <canal> <instalador> <notas.txt> <salida.json> [reserva.pem] | comprobar <canal> <archivo.json>");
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

// La teclea una persona y no se ve. No se admite de otro programa: así no acaba en un guion, un registro ni un chat.
static string AskPassword(string question)
{
    if (Console.IsInputRedirected)
    {
        throw new InvalidOperationException("La contraseña se teclea en una ventana de PowerShell, no desde otro programa.");
    }

    Console.Write(question);
    var typed = new System.Text.StringBuilder();
    while (Console.ReadKey(intercept: true) is var key && key.Key != ConsoleKey.Enter)
    {
        if (key.Key == ConsoleKey.Backspace)
        {
            typed.Length = Math.Max(0, typed.Length - 1);
        }
        else if (!char.IsControl(key.KeyChar))
        {
            typed.Append(key.KeyChar);
        }
    }

    Console.WriteLine();
    return typed.ToString();
}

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
