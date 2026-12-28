namespace TeXSync.App;

/// <summary>
/// Dónde guarda TeXSync lo suyo en este usuario. Para probar una copia sin tocar los ajustes ni los recientes de quien usa el equipo, la variable
/// <c>TEXSYNC_DATOS</c> dice otra carpeta y todo va a ella. El LaTeX no cambia de sitio.
/// </summary>
internal static class UserFolder
{
    private static readonly string? Other = Environment.GetEnvironmentVariable("TEXSYNC_DATOS") is { Length: > 0 } folder ? Path.GetFullPath(folder) : null;

    /// <summary>Los ajustes, los recientes y el diccionario personal: lo que Windows puede llevar con el usuario a otro equipo.</summary>
    public static string Settings { get; } = Of(Environment.SpecialFolder.ApplicationData);

    /// <summary>Lo que solo vale en este equipo: las copias de recuperación, el historial, los dibujos y las actualizaciones bajadas.</summary>
    public static string Local { get; } = Of(Environment.SpecialFolder.LocalApplicationData);

    private static string Of(Environment.SpecialFolder folder) => Other ?? Path.Combine(Environment.GetFolderPath(folder), "TeXSync");
}
