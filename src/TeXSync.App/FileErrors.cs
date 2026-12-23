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
            return exception.Message;
        }

        // Al reemplazar un archivo que otro programa tiene abierto, Windows contesta "acceso denegado".
        return path is null || !File.Exists(path) ? "no tienes permiso para escribir en esa carpeta."
            : File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly) ? "el archivo es de solo lectura. Usa Guardar como (F12)."
            : IsInUse(path) ? InUse
            : "no tienes permiso para cambiar ese archivo. Usa Guardar como (F12).";
    }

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
