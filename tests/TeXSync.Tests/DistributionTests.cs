using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using TeXSync.Distribution;
using TeXSync.Publishing;

namespace TeXSync.Tests;

public sealed class DistributionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("texsync-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Versions_follow_the_order_of_releases()
    {
        string[] order = ["0.1.0-preliminar.1", "0.1.0-preliminar.2", "0.1.0-preliminar.10", "0.1.0", "0.1.1", "0.2.0-preliminar.1", "0.2.0", "1.0.0"];
        Assert.Equal(order, order.Reverse().Select(Parse).Order().Select(v => v.ToString()));
        Assert.False(AppVersion.TryParse("1.0", out _));
        Assert.False(AppVersion.TryParse("1.0.0-", out _));
    }

    [Fact]
    public void A_channel_is_only_read_if_TeXSync_signed_it()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var release = Offer("0.2.0-preliminar.1", Release.Downloads + "v0.2.0-preliminar.1/TeXSync-0.2.0-preliminar.1.exe");
        var file = ChannelFile.Write(UpdateChannel.Preview, release, key);

        Assert.Equal(release.Sha256, ChannelFile.Read(file, UpdateChannel.Preview, [Public(other), Public(key)]).Sha256);
        Assert.Throws<InvalidDataException>(() => ChannelFile.Read(file, UpdateChannel.Preview, [Public(other)]));
        Assert.Throws<InvalidDataException>(() => ChannelFile.Read(file, UpdateChannel.Preview, []));
        Assert.Throws<InvalidDataException>(() => ChannelFile.Read(file, UpdateChannel.Stable, [Public(key)]));
        Assert.Throws<InvalidDataException>(() => ChannelFile.Read("{}"u8, UpdateChannel.Stable, [Public(key)]));

        // Una preliminar no sale por el estable, ni un instalador de otro sitio por ninguno.
        Assert.Throws<InvalidDataException>(() => ChannelFile.Write(UpdateChannel.Stable, release, key));
        Assert.Throws<InvalidDataException>(() => ChannelFile.Write(UpdateChannel.Stable, Offer("0.2.0", "https://example.com/TeXSync-0.2.0.exe"), key));

        static string Public(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    [Fact]
    public void The_keys_of_the_app_are_different_and_well_written()
    {
        Assert.Equal(ChannelFile.PublicKeys.Length, ChannelFile.PublicKeys.Distinct().Count());
        foreach (var key in ChannelFile.PublicKeys)
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            Assert.Equal(256, ecdsa.KeySize);
        }
    }

    [Fact]
    public void The_reserve_key_signs_only_with_its_password_and_never_lands_in_a_repository()
    {
        const string password = "una contraseña larga";
        var path = Path.Combine(_folder, "reserva.pem");
        var publicPart = ReserveKey.Create(path, password);

        Assert.StartsWith("-----BEGIN ENCRYPTED PRIVATE KEY-----", File.ReadAllText(path), StringComparison.Ordinal);
        using (var key = ReserveKey.Open(path, password))
        {
            var release = Offer("0.2.0-preliminar.1", Release.Downloads + "v0.2.0-preliminar.1/TeXSync-0.2.0-preliminar.1.exe");
            var file = ChannelFile.Write(UpdateChannel.Preview, release, key);
            Assert.Equal(release.Version, ChannelFile.Read(file, UpdateChannel.Preview, [publicPart]).Version);
        }

        Assert.Throws<InvalidDataException>(() => ReserveKey.Open(path, "otra contraseña larga"));
        Assert.Throws<IOException>(() => ReserveKey.Create(path, password)); // La que hay no se pisa.
        Assert.Throws<ArgumentException>(() => ReserveKey.Create(Path.Combine(_folder, "corta.pem"), "corta"));

        var repository = Directory.CreateDirectory(Path.Combine(_folder, "repo", ".git")).Parent!.FullName;
        Assert.Throws<ArgumentException>(() => ReserveKey.Create(Path.Combine(repository, "reserva.pem"), password));
        Assert.Empty(Directory.GetFiles(repository));
    }

    [Fact]
    public void Installing_replaces_the_previous_version_and_keeps_it_if_the_new_one_is_damaged()
    {
        var installation = new Installation(Path.Combine(_folder, "TeXSync"));
        installation.Install(Package(("TeXSync", "uno"), ("viejo.dll", "x")), Parse("0.1.0"));
        installation.Install(Package(("TeXSync", "dos"), ("datos/a.txt", "a")), Parse("0.2.0"));

        Assert.Equal("0.2.0", installation.Version!.ToString());
        Assert.Equal("dos", File.ReadAllText(Path.Combine(installation.Folder, "TeXSync")));
        Assert.True(File.Exists(Path.Combine(installation.Folder, "datos", "a.txt")));
        Assert.False(File.Exists(Path.Combine(installation.Folder, "viejo.dll")));

        Assert.Throws<InvalidDataException>(() => installation.Install(Package(("../fuera.txt", "x")), Parse("0.3.0")));
        Assert.Equal("0.2.0", installation.Version!.ToString());
        Assert.Equal([installation.Folder], Directory.GetFileSystemEntries(_folder));
    }

    [Fact]
    public void An_error_of_the_system_is_told_without_its_English_nor_its_paths()
    {
        var missing = Path.Combine(_folder, "no está", "lista.txt");
        Exception[] errors =
        [
            Assert.ThrowsAny<Exception>(() => File.Delete(missing)),
            Assert.ThrowsAny<Exception>(() => File.ReadAllText(missing)),
            Assert.ThrowsAny<Exception>(() => System.Diagnostics.Process.Start(missing)),
            new IOException("The device is not ready: " + missing, unchecked((int)0x80070015)),
            new UnauthorizedAccessException($"Access to the path '{missing}' is denied."),
        ];

        Assert.All(errors, error =>
        {
            var told = SystemErrors.Tell(error, "No se pudo");
            Assert.StartsWith("No se pudo: ", told, StringComparison.Ordinal);
            Assert.DoesNotContain("lista.txt", told, StringComparison.Ordinal);
            Assert.DoesNotContain(" the ", told, StringComparison.OrdinalIgnoreCase);
        });

        var ours = Assert.Throws<InvalidDataException>(() => ChannelFile.Read([], default, []));
        Assert.Equal(ours.Message, SystemErrors.Tell(ours, "No se pudo"));
    }

    [Theory]
    [InlineData(32, "Cierra TeXSync")]
    [InlineData(5, "Cierra TeXSync")]
    [InlineData(112, "Libera espacio")]
    [InlineData(1117, "error 1117")]
    public void A_failed_installation_says_in_plain_words_what_to_do(int error, string advice)
    {
        var told = Installation.Explain(new IOException("The process cannot access the file.", unchecked((int)0x80070000) | error), _folder);
        Assert.Contains(advice, told, StringComparison.Ordinal);
        Assert.DoesNotContain("process", told, StringComparison.Ordinal);
    }

    [Fact]
    public void An_interrupted_change_of_version_goes_back_to_the_previous_one()
    {
        var installation = new Installation(Path.Combine(_folder, "TeXSync"));
        installation.Install(Package(("TeXSync", "uno")), Parse("0.1.0"));
        Directory.Move(installation.Folder, installation.Folder + ".anterior");

        installation.Recover();

        Assert.Equal("0.1.0", installation.Version!.ToString());
    }

    [Fact]
    public void A_folder_with_other_things_is_never_replaced()
    {
        File.WriteAllText(Path.Combine(_folder, "tesis.docx"), "mía");

        Assert.Equal(Path.Combine(_folder, "TeXSync"), Installation.FolderIn(_folder));
        Assert.Throws<IOException>(() => new Installation(_folder).Install(Package(("TeXSync", "uno")), Parse("0.1.0")));
        Assert.True(File.Exists(Path.Combine(_folder, "tesis.docx")));
    }

    private static AppVersion Parse(string text) => AppVersion.TryParse(text, out var version) ? version : throw new FormatException(text);

    private static Release Offer(string version, string address) => new(version, new DateOnly(2026, 12, 24), ["Algo nuevo"], new Uri(address), 1000, new string('a', 64));

    private static MemoryStream Package(params (string Path, string Text)[] files)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, text) in files)
            {
                using var entry = zip.CreateEntry(path).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        }

        stream.Position = 0;
        return stream;
    }
}
