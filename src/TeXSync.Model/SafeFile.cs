namespace TeXSync.Model;

/// <summary>Escribe un archivo entero al lado y lo cambia por el de antes al final: si algo falla, el de antes sigue ahí.</summary>
public static class SafeFile
{
    /// <param name="write">Escribe el contenido, sin cerrar el archivo. Las excepciones, suyas o del disco, llegan a quien llama, y no queda nada a medias.</param>
    public static void Write(string path, Action<Stream> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        var temporary = path + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
            {
                write(stream);
                stream.Flush(flushToDisk: true); // Sin esto, un corte de luz justo después puede dejar vacío el archivo nuevo.
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Se sobrescribirá la próxima vez.
        }
    }
}
