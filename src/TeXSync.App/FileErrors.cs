using TeXSync.Distribution;

namespace TeXSync.App;

/// <summary>Por qué no se pudo escribir un archivo, en palabras de quien lo usa: el sistema lo dice en su idioma y sin la causa.</summary>
internal static class FileErrors
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    /// <summary>La causa de <paramref name="exception"/> al escribir en <paramref name="path"/>, si se conoce el archivo.</summary>
    public static string Explain(Exception exception, string? path = null)
    {
        if (exception is IOException && exception.HResult is SharingViolation or LockViolation)
        {
            return InUse;
        }

        if (exception is not UnauthorizedAccessException)
        {
            return SystemErrors.Reason(exception);
        }

        // Al reemplazar un archivo que otro programa tiene abierto, Windows contesta "acceso denegado".
        return path is null || !File.Exists(path) ? "no tienes permiso para escribir en esa carpeta."
            : File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly) ? "el archivo es de solo lectura. Usa Guardar como (F12)."
            : IsInUse(path) ? InUse
            : "no tienes permiso para cambiar ese archivo. Usa Guardar como (F12).";
    }

    /// <summary>¿Es un fallo al abrir un archivo que se puede contar a quien lo abre?</summary>
    public static bool IsOpening(Exception exception) => exception is InvalidDataException or System.Xml.XmlException or IOException or UnauthorizedAccessException;

    /// <summary>La causa de no poder abrir un archivo.</summary>
    public static string ExplainOpening(Exception exception) => exception switch
    {
        FileNotFoundException or DirectoryNotFoundException => "el archivo no existe o ya no está ahí.",
        UnauthorizedAccessException => "no tienes permiso para leer ese archivo.",
        // Los avisos de TeXSync ya dicen la causa; los del sistema, en inglés, son de un archivo que no se puede descomprimir.
        InvalidDataException when exception.Source?.StartsWith("TeXSync", StringComparison.Ordinal) == true => exception.Message,
        InvalidDataException or System.Xml.XmlException => "el archivo está dañado: una de sus partes no se puede leer.",
        _ when exception.HResult is SharingViolation or LockViolation => "el archivo está abierto en otro programa que no deja leerlo. Ciérralo allí y vuelve a abrirlo.",
        _ => SystemErrors.Reason(exception),
    };

    private const string InUse = "el archivo está abierto en otro programa, como Word o PowerPoint. Ciérralo allí y vuelve a guardar.";

    private static bool IsInUse(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
