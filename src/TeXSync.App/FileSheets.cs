using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>El icono de un archivo, una hoja con la franja de su formato, y cómo se nombran su clase y su carpeta.</summary>
internal static class FileSheets
{
    public static void Set(Border sheet, TextBlock label, string format)
    {
        (string Class, string Text) = format switch
        {
            DocumentFile.Latex => ("latex", "TEX"),
            DocumentFile.PowerPoint => ("slides", "PPT"),
            DocumentFile.Pdf => ("pdf", "PDF"),
            ProjectFile.Extension => ("project", string.Empty),
            _ => ("word", "W"),
        };
        sheet.Classes.RemoveAll(["word", "latex", "slides", "pdf", "project"]);
        sheet.Classes.Add(Class);
        label.Text = Text;
    }

    /// <summary>El formato con el que se enseña un archivo: el suyo o, si es un proyecto, el de los proyectos.</summary>
    public static string FormatOf(string name, TeXSync.Model.Document? document = null) =>
        ProjectFile.IsProject(name) ? ProjectFile.Extension : DocumentFile.IsPdf(name) ? DocumentFile.Pdf : DocumentFile.FormatOf(name, document);

    public static string KindOf(string format) => format switch
    {
        DocumentFile.Latex => "LaTeX",
        DocumentFile.PowerPoint => "Presentación",
        DocumentFile.Pdf => "PDF",
        ProjectFile.Extension => "Proyecto",
        _ => "Documento",
    };

    /// <summary>
    /// Las dos últimas carpetas de una ruta, que son las que la distinguen: «Documentos, Laboratorio». La de documentos se
    /// llama como la enseña el Explorador, no como en el disco («Documents»).
    /// </summary>
    public static string ShortFolder(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify);
        if (documents.Length > 0 && (folder + Path.DirectorySeparatorChar).StartsWith(documents + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            folder = "Documentos" + folder[documents.Length..];
        }

        var parts = folder.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? path : string.Join(", ", parts.TakeLast(2));
    }
}
