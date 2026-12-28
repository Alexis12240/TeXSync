namespace TeXSync.Tex;

/// <summary>
/// Los archivos de una compilación. En Windows otro programa puede tenerlos abiertos un momento, sobre todo un antivirus que mira
/// lo recién escrito: se comparten y, si aun así no dejan, se espera un poco. No es para el hilo de la interfaz.
/// </summary>
internal static class TexFiles
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    public static byte[] Read(string file) => Insist(() =>
    {
        using var stream = Open(file);
        var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    });

    public static string ReadText(string file)
    {
        using var reader = new StreamReader(new MemoryStream(Read(file)));
        return reader.ReadToEnd();
    }

    public static void Write(string file, ReadOnlySpan<byte> bytes)
    {
        var copy = bytes.ToArray();
        Insist(() => File.WriteAllBytes(file, copy));
    }

    public static void Write(string file, string text) => Insist(() => File.WriteAllText(file, text));

    public static void Delete(string file) => Insist(() => File.Delete(file));

    /// <summary>Para leer, aunque otro lo esté escribiendo.</summary>
    public static FileStream Open(string file) => new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static void Insist(Action act) => Insist(() =>
    {
        act();
        return true;
    });

    private static T Insist<T>(Func<T> act)
    {
        var until = DateTime.UtcNow + Patience;
        for (var wait = 10; ; wait = Math.Min(wait * 2, 200))
        {
            try
            {
                return act();
            }
            catch (Exception exception) when (DateTime.UtcNow < until && exception is UnauthorizedAccessException or (IOException and not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException)))
            {
                Thread.Sleep(wait);
            }
        }
    }
}
