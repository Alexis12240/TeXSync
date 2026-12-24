using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>Si un PDF nuevo lleva dentro el documento del que sale.</summary>
internal enum PdfOriginalChoice
{
    Ask,
    Always,
    Never,
}

/// <summary>
/// El original que un PDF lleva dentro: un proyecto <c>.tsync</c> adjunto, que cualquier lector de PDF enseña entre sus adjuntos (ADR-0037).
/// Va solo el documento como quedó, sin sus versiones ni sus comentarios de aparte: quien reciba el PDF puede abrirlo.
/// </summary>
internal static class PdfOriginal
{
    /// <summary>Se añade al nombre cuando el PDF cambió después sin él: ya no dicen lo mismo.</summary>
    private const string Older = " (anterior a los cambios del PDF)";

    public static bool IsOlder(string name) => Path.GetFileNameWithoutExtension(name).EndsWith(Older, StringComparison.Ordinal);

    /// <summary>El nombre del documento, sin extensión ni caracteres que un archivo no pueda llevar: viene de fuera.</summary>
    public static string NameOf(string attachment)
    {
        var name = Path.GetFileNameWithoutExtension(attachment.Replace('\\', '/').Split('/')[^1]);
        name = name.EndsWith(Older, StringComparison.Ordinal) ? name[..^Older.Length] : name;
        name = string.Concat(name.Where(c => !char.IsControl(c) && !"\\/:*?\"<>|".Contains(c, StringComparison.Ordinal))).Trim().TrimEnd('.');
        return name.Length > 0 ? name : "Original";
    }

    /// <summary>El PDF con su documento dentro.</summary>
    public static byte[] Into(byte[] pdf, Document document, string name) => InFolder(folder =>
    {
        var path = Path.Combine(folder, name + ProjectFile.Extension);
        using (var file = ProjectFile.New(path))
        {
            file.Save(document, [], string.Empty);
        }

        return PdfView.WithAttachment(pdf, name + ProjectFile.Extension, File.ReadAllBytes(path));
    });

    /// <summary>El documento que lleva dentro, si dice lo mismo que el PDF; <c>null</c> si no lleva o el PDF cambió después.</summary>
    public static Document? Of(PdfView pdf) => pdf.IsEdited || pdf.Attachment(ProjectFile.Extension) is not { } original || IsOlder(original.Name) ? null : InFolder(folder =>
    {
        var path = Path.Combine(folder, "original" + ProjectFile.Extension);
        File.WriteAllBytes(path, original.Content);
        return ProjectFile.Read(path);
    });

    private static T InFolder<T>(Func<string, T> action)
    {
        var folder = Directory.CreateTempSubdirectory("TeXSync").FullName;
        try
        {
            return action(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>El PDF para guardarlo: si se cambió y lleva su original, este queda marcado como anterior a los cambios.</summary>
    public static byte[] AfterChanges(PdfView pdf)
    {
        var bytes = pdf.Save();
        return pdf.IsEdited && pdf.Attachment(ProjectFile.Extension) is { } original && !IsOlder(original.Name)
            ? PdfView.WithAttachment(bytes, NameOf(original.Name) + Older + ProjectFile.Extension, original.Content)
            : bytes;
    }
}
