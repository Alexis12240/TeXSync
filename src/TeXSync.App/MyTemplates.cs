using System.Buffers;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Las plantillas propias, una carpeta por cada una con el documento y lo que necesita (las imágenes de uno de LaTeX, por
/// ejemplo). El nombre de la carpeta es el de la plantilla.
/// </summary>
internal static class MyTemplates
{
    private const string FileName = "plantilla";

    /// <summary>Lo que no puede llevar un nombre de carpeta en Windows, sea cual sea el sistema.</summary>
    private static readonly SearchValues<char> Forbidden = SearchValues.Create(['\\', '/', ':', '*', '?', '"', '<', '>', '|']);

    internal static string Folder { get; set; } = Path.Combine(UserFolder.Settings, "Plantillas");

    public static IReadOnlyList<Template> All()
    {
        try
        {
            return Directory.Exists(Folder)
                ? [.. Directory.EnumerateDirectories(Folder).Order(StringComparer.CurrentCultureIgnoreCase).Select(Read).OfType<Template>()]
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static Template? Read(string folder)
    {
        if (DocumentFile.Extensions.Select(e => Path.Combine(folder, FileName + e)).FirstOrDefault(File.Exists) is not { } path)
        {
            return null;
        }

        var format = DocumentFile.FormatOf(path);
        return new Template(format, Path.GetFileName(folder), Templates.Start, "Plantilla tuya", title => Templates.Fill(File.ReadAllBytes(path), format, folder, title)) { IsMine = true };
    }

    /// <summary>Guarda el documento como plantilla. Las excepciones son las de no poder escribirla.</summary>
    /// <param name="format">El del documento: es el de los archivos que se crearán con ella.</param>
    public static void Add(Document document, string name, string format)
    {
        var folder = Path.Combine(Folder, name);
        Directory.CreateDirectory(folder);
        try
        {
            DocumentFile.Save(document, Path.Combine(folder, FileName + format));
        }
        catch
        {
            Directory.Delete(folder, recursive: true); // A medias no serviría, y ocuparía el nombre.
            throw;
        }
    }

    public static void Rename(string name, string to)
    {
        if (name != to)
        {
            Directory.Move(Path.Combine(Folder, name), Path.Combine(Folder, to));
        }
    }

    public static void Remove(string name) => Directory.Delete(Path.Combine(Folder, name), recursive: true);

    /// <summary>Se le puede poner ese nombre: vale para una carpeta y no lo tiene otra.</summary>
    /// <param name="current">El que tiene ahora, que también vale.</param>
    public static bool IsFree(string name, string? current = null)
    {
        name = name.Trim();
        return name.Length is > 0 and <= 80 && !name.AsSpan().ContainsAny(Forbidden) && !name.Any(char.IsControl) && !name.EndsWith('.')
            && (string.Equals(name, current, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(Path.Combine(Folder, name)));
    }

    /// <summary>Un nombre libre parecido a ese, para proponerlo.</summary>
    public static string Suggest(string name)
    {
        name = string.Concat(name.Where(c => !Forbidden.Contains(c) && !char.IsControl(c))).Trim().TrimEnd('.');
        name = name.Length == 0 ? "Mi plantilla" : name[..Math.Min(name.Length, 70)].Trim();
        return Enumerable.Range(1, 1000).Select(i => i == 1 ? name : $"{name} {i}").First(n => IsFree(n));
    }
}
