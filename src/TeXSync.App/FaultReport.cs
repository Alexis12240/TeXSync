using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Distribution;

namespace TeXSync.App;

/// <summary>
/// Lo que se cuenta de un fallo, y nada más: es una lista cerrada. El mensaje del error no está porque suele llevar rutas, nombres de archivo o
/// texto del documento; lo demás sale de TeXSync y de Windows, no de lo que se escribe. Solo <see cref="Text"/> lo escribe una persona, para
/// contar un problema, y pasa antes por <see cref="Clean"/>.
/// </summary>
/// <param name="Id">El mismo para el mismo fallo en cualquier equipo y versión: sirve para juntarlos. Vacío si lo cuenta una persona.</param>
/// <param name="Format">Word, PowerPoint, LaTeX, PDF o ninguno.</param>
/// <param name="Errors">Las clases del error, de fuera adentro.</param>
/// <param name="Calls">Por dónde iba el programa: nombres de su código, el más cercano al fallo primero.</param>
/// <param name="Closed">TeXSync se cerró.</param>
internal sealed partial record FaultReport(string Id, string Version, string System, string Format, string[] Errors, string Code, string[] Calls, bool Closed, string Text)
{
    public const int MaxText = 2000;

    private const int MaxCalls = 30;
    private const int MaxErrors = 5;
    private const int MaxName = 160;

    /// <summary>De quién es el código que se nombra. Lo que no sea de aquí no se cuenta.</summary>
    private static readonly string[] Known = ["TeXSync", "Avalonia", "System", "Microsoft", "SkiaSharp", "HarfBuzzSharp", "DocumentFormat"];

    public bool IsWritten => Text.Length > 0;

    public static FaultReport Of(Exception fault, string format, bool closed)
    {
        // AggregateException solo envuelve: interesa lo de dentro.
        var chain = new List<Exception>();
        for (var one = fault; one is not null && chain.Count < MaxErrors; one = one.InnerException)
        {
            chain.Add(one);
        }

        var calls = chain[^1..].Concat(chain[..^1]).Select(CallsOf).FirstOrDefault(c => c.Length > 0) ?? [];
        string[] errors = [.. chain.Select(NameOf)];
        return new(IdOf(errors[^1], calls), AppVersion.Current.ToString(), ThisSystem, format, errors, "0x" + chain[^1].HResult.ToString("X8", CultureInfo.InvariantCulture), calls, closed, string.Empty);
    }

    /// <summary>Lo que cuenta una persona.</summary>
    public static FaultReport Written(string text, string format) => new(string.Empty, AppVersion.Current.ToString(), ThisSystem, format, [], string.Empty, [], false, Clean(text));

    /// <summary>Todo lo que se manda, tal como se enseña antes de mandarlo.</summary>
    public string Tell()
    {
        var text = new StringBuilder();
        if (IsWritten)
        {
            text.Append(Text).Append("\n\n");
        }

        text.Append(CultureInfo.InvariantCulture, $"TeXSync {Version}\n{System}\nDocumento: {Format}");
        if (!IsWritten)
        {
            text.Append(CultureInfo.InvariantCulture, $"\nFallo {Id}, {(Closed ? "TeXSync se cerró" : "TeXSync siguió abierto")}\nError: {string.Join(" > ", Errors)} ({Code})\nDónde:");
            foreach (var call in Calls)
            {
                text.Append("\n  ").Append(call);
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// Quita del texto lo que dice quién es alguien: las rutas, los correos y los nombres de usuario y de equipo. No puede saber
    /// si hay algo más; por eso se enseña el resultado antes de mandarlo.
    /// </summary>
    internal static string Clean(string text) => Clean(text, Environment.UserName, Environment.MachineName);

    internal static string Clean(string text, params string[] names)
    {
        text = Paths().Replace(text, "[ruta]");
        text = Mails().Replace(text, "[correo]");
        foreach (var name in names.Where(n => n.Length > 2))
        {
            text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", "[nombre]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        text = text.ReplaceLineEndings("\n").Trim();
        return text.Length <= MaxText ? text : text[..(char.IsHighSurrogate(text[MaxText - 1]) ? MaxText - 1 : MaxText)];
    }

    /// <summary>
    /// Los nombres llevan espacios, así que no se sabe dónde acaba una ruta y empieza lo que sigue. Acaba en sus comillas, o en la primera
    /// extensión de documento si lo que queda del renglón no puede ser parte de ella: ni otra carpeta ni otra extensión. Si no
    /// se puede saber, se quita el renglón hasta el final: mejor perder unas palabras que dejar medio nombre.
    /// </summary>
    [GeneratedRegex(
        """
        (?: file:/+ | (?<!\w)[A-Za-z]:[\\/] | \\\\ | (?<!\S)~?/(?=[^\s/]+/) )
        (?:
            (?<=«(?:file:/+|[A-Za-z]:[\\/]|\\\\|~?/)) [^\r\n»]* (?=»)
          | (?<=“(?:file:/+|[A-Za-z]:[\\/]|\\\\|~?/)) [^\r\n”]* (?=”)
          | [^\r\n"<>|*?]*?
            \.(?:docx?|docm|dotx|dotm|pptx?|pptm|potx|potm|xlsx?|csv|tex|bib|cls|sty|pdf|tsync|txt|rtf|odt|md|html?|png|jpe?g|gif|svg|eps|tiff?|emf|wmf|bmp|webp|zip|log)
            (?![\w\-]) (?!\.\w)
            (?= (?: (?! \\ | /(?<!\d/(?=\d))(?<!\by/(?=o\b)) | [\w)\]]\.\p{L} ) [^\r\n"<>|*?] )*
                (?: [\r\n"<>|*?] | \z | (?<!\w)[A-Za-z]:[\\/] | (?<=\s)\\\\ ) )
          | [^\r\n"<>|*?]*
        )
        """,
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Paths();

    [GeneratedRegex(@"[^\s@<>()""']+@[^\s@<>()""']+\.\w+", RegexOptions.CultureInvariant)]
    private static partial Regex Mails();

    /// <summary>De Windows basta su número; del equipo, la clase de procesador.</summary>
    private static string ThisSystem { get; } =
        (OperatingSystem.IsWindows() ? "Windows " + Environment.OSVersion.Version.ToString(3) : OperatingSystem.IsMacOS() ? "macOS" : "Linux") + " " + RuntimeInformation.ProcessArchitecture;

    private static string NameOf(Exception exception) =>
        exception.GetType() is var type && IsKnown(type.Assembly.GetName().Name) && type.FullName is { } name ? Plain(name) : "otro";

    /// <summary>Los nombres del código por donde pasó el error. Nunca el texto de la pila: con él van las carpetas de quien compiló.</summary>
    private static string[] CallsOf(Exception exception) =>
    [
        .. new StackTrace(exception, fNeedFileInfo: false).GetFrames()
            .Select(DiagnosticMethodInfo.Create)
            .Where(m => m is not null && IsKnown(m.DeclaringAssemblyName))
            .Select(m => Plain(m!.DeclaringTypeName ?? string.Empty) + "." + Plain(m.Name))
            .Take(MaxCalls),
    ];

    private static bool IsKnown(string? assembly) => assembly is not null && Known.Contains(assembly.Split('.', ',')[0], StringComparer.Ordinal);

    /// <summary>Solo lo que cabe en un nombre de código, sin los tipos con que se rellena uno genérico.</summary>
    private static string Plain(string name)
    {
        name = name.Split('[')[0];
        return string.Concat(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '<' or '>' or '`' or '+' or '|' or ',').Take(MaxName));
    }

    /// <summary>El error y los tres sitios de TeXSync más cercanos, sin los números que el compilador cambia en cada versión.</summary>
    private static string IdOf(string error, string[] calls)
    {
        var ours = calls.Where(c => c.StartsWith("TeXSync.", StringComparison.Ordinal)).Take(3).ToArray();
        var places = (ours.Length > 0 ? ours : [.. calls.Take(3)]).Select(c => Numbers().Replace(c, ">"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', places.Prepend(error)))))[..12];
    }

    [GeneratedRegex(@">[A-Za-z]__[\w|]*")]
    private static partial Regex Numbers();
}
