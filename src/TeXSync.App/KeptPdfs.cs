using System.Security.Cryptography;
using System.Text;

namespace TeXSync.App;

/// <summary>El último PDF de cada documento de LaTeX, para enseñarlo al volver a abrirlo mientras sale el nuevo.</summary>
internal static class KeptPdfs
{
    private const int Most = 30;

    /// <summary>Uno enorme tardaría en guardarse más de lo que ahorra.</summary>
    private const int Largest = 60_000_000;

    internal static string Folder { get; set; } = Path.Combine(UserFolder.Local, "pdf");

    /// <param name="IsOwn">Lo guardó TeXSync; si no, estaba junto al documento.</param>
    /// <param name="IsOld">El documento cambió después.</param>
    public sealed record Found(string Name, byte[] Bytes, bool IsOwn, bool IsOld);

    private static string PathOf(string document) => Path.Combine(Folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(document).ToUpperInvariant())))[..32] + ".pdf");

    public static void Keep(string document, byte[] pdf)
    {
        if (pdf.Length > Largest)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Folder);
            var temporary = Path.Combine(Folder, Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(temporary, pdf);
            File.Move(temporary, PathOf(document), overwrite: true);
            foreach (var old in new DirectoryInfo(Folder).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).Skip(Most))
            {
                old.Delete();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Solo ahorraba una espera.
        }
    }

    /// <summary>El más nuevo entre el que guardó TeXSync y el que hay junto al documento con su nombre; <c>null</c> si no hay.</summary>
    /// <param name="document">El archivo abierto: el <c>.tex</c> o el proyecto que lo lleva.</param>
    /// <param name="code">El <c>.tex</c>.</param>
    public static Found? Latest(string document, string code)
    {
        try
        {
            var own = PathOf(document);
            var file = new[] { Path.ChangeExtension(code, ".pdf"), own }.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            return file is null || new FileInfo(file).Length > Largest ? null
                : new(Path.GetFileName(file), File.ReadAllBytes(file), file == own, File.GetLastWriteTimeUtc(file) < File.GetLastWriteTimeUtc(code));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null; // Otro programa lo tiene abierto.
        }
    }
}
