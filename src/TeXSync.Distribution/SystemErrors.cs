using System.ComponentModel;
using System.Diagnostics;

namespace TeXSync.Distribution;

/// <summary>
/// Lo que se le cuenta a la persona de un error que nadie esperaba. Los avisos de TeXSync ya dicen qué pasó y qué hacer; los del
/// sistema vienen en inglés y con rutas, y solo se cuenta la causa.
/// </summary>
public static class SystemErrors
{
    /// <summary>El aviso de TeXSync tal cual, o qué no se pudo y por qué.</summary>
    /// <param name="what">Lo que no se pudo, como «No se pudo abrir».</param>
    public static string Tell(Exception exception, string what) => IsOurs(exception) ? exception.Message : $"{what}: {Reason(exception)}";

    /// <summary>La causa, para seguir a «No se pudo…:».</summary>
    public static string Reason(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        const int notFound = 2, noFolder = 3, accessDenied = 5, unixAccessDenied = 13, sharingViolation = 32, lockViolation = 33, handleDiskFull = 39, diskFull = 112, virus = 225, blocked = 1260;
        if (exception is HttpRequestException or HttpIOException)
        {
            return "revisa la conexión a internet.";
        }

        if (IsOurs(exception))
        {
            return exception.Message;
        }

        var error = exception is Win32Exception program ? program.NativeErrorCode
            : (exception.HResult & 0xFFFF0000) == 0x80070000 ? exception.HResult & 0xFFFF : 0;
        return error switch
        {
            sharingViolation or lockViolation => "otro programa está usando uno de los archivos. Espera un momento o ciérralo, y vuelve a intentarlo.",
            handleDiskFull or diskFull => "no hay sitio en el disco. Libera espacio y vuelve a intentarlo.",
            virus or blocked => "el antivirus o la configuración del equipo no lo permite.",
            _ when exception is FileNotFoundException or DirectoryNotFoundException || error is notFound or noFolder => "no se encontró un archivo necesario. Vuelve a intentarlo.",
            _ when exception is UnauthorizedAccessException || error is accessDenied or unixAccessDenied => "no hay permiso para usar uno de los archivos.",
            _ => $"el sistema no lo permitió (error {(error != 0 ? error : exception.HResult & 0xFFFF)}). Vuelve a intentarlo.",
        };
    }

    /// <summary>
    /// ¿Lo lanzó TeXSync, con su propio mensaje? Se mira en qué biblioteca nació: <see cref="Exception.Source"/> lo dice con .NET,
    /// pero con Native AOT solo contesta «&lt;unknown&gt;».
    /// </summary>
    public static bool IsOurs(Exception exception) =>
        new StackTrace(exception).GetFrame(0) is { } frame && DiagnosticMethodInfo.Create(frame)?.DeclaringAssemblyName?.StartsWith("TeXSync", StringComparison.Ordinal) == true;
}
