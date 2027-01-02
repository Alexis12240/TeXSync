using System.Runtime.CompilerServices;
using TeXSync.Distribution;

namespace TeXSync.App;

/// <summary>
/// La configuración de TeXSync, una sola para todas las ventanas, en <c>%APPDATA%/TeXSync/ajustes.txt</c>: una línea
/// <c>nombre=valor</c> por cada ajuste cambiado. Mientras nadie llame a <see cref="Load"/>, como en las pruebas, vive solo
/// en la memoria y no toca la del usuario.
/// </summary>
internal static class Settings
{
    private static readonly string File = Path.Combine(UserFolder.Settings, "ajustes.txt");

    private static readonly Dictionary<string, string> Values = new(StringComparer.Ordinal);

    private static bool _persists;

    /// <summary>Se produce al cambiar un ajuste, con su nombre.</summary>
    public static event Action<string>? Changed;

    /// <summary>El tema elegido, por su nombre; <see cref="AppTheme.System"/> sigue el de Windows.</summary>
    public static string Theme { get => Text(AppTheme.System); set => Set(value); }

    /// <summary>El color de la app, por su nombre.</summary>
    public static string Accent { get => Text(AppAccent.All[0].Name); set => Set(value); }

    /// <summary>Con un tema oscuro, la hoja también se ve oscura.</summary>
    public static bool DarkPage { get => Flag(false); set => Set(value); }

    /// <summary>La cinta y sus botones, más pequeños.</summary>
    public static bool Compact { get => Flag(false); set => Set(value); }

    /// <summary>La curva del inicio se mueve despacio.</summary>
    public static bool MovingCurve { get => Flag(true); set => Set(value); }

    /// <summary>La animación al abrir la app.</summary>
    public static IntroLength Intro { get => Choice(IntroLength.Full); set => Set(value); }

    public static RibbonMode Ribbon { get => Choice(RibbonMode.Full); set => Set(value); }

    public static bool AutoSave { get => Flag(true); set => Set(value); }

    /// <summary>Word y PowerPoint se abren con la pantalla dividida.</summary>
    public static bool SplitPages { get => Flag(false); set => Set(value); }

    /// <summary>LaTeX se abre con la pantalla dividida.</summary>
    public static bool SplitCode { get => Flag(true); set => Set(value); }

    public static bool LinkSides { get => Flag(true); set => Set(value); }

    /// <summary>Las notas del orador se ven bajo la diapositiva.</summary>
    public static bool SpeakerNotes { get => Flag(true); set => Set(value); }

    /// <summary>La barra que aparece junto al texto seleccionado.</summary>
    public static bool SelectionBar { get => Flag(true); set => Set(value); }

    public static string CodeFont { get => Text("OpenMono"); set => Set(value); }

    public static int CodeSize { get => int.TryParse(Text("14"), out var size) ? size : 14; set => Set(value); }

    /// <summary>Cada sección y cada entorno del código lleva el color de su nivel.</summary>
    public static bool CodeLevels { get => Flag(true); set => Set(value); }

    /// <summary>En la sangría, una raya por cada entorno abierto.</summary>
    public static bool CodeGuides { get => Flag(true); set => Set(value); }

    /// <summary>El conjunto de colores del código, por su nombre.</summary>
    public static string CodePalette { get => Text(CodeColors.Automatic); set => Set(value); }

    /// <summary>Buscar abre también el panel de navegación, si no se cerró la última vez.</summary>
    public static bool Navigation { get => Flag(true); set => Set(value); }

    /// <summary>El gestor de archivos, abierto a la derecha.</summary>
    public static bool Files { get => Flag(false); set => Set(value); }

    /// <summary>El código LaTeX se revisa mientras se escribe.</summary>
    public static bool Check { get => Flag(true); set => Set(value); }

    /// <summary>La revisión también señala detalles de estilo.</summary>
    public static bool CheckSuggestions { get => Flag(true); set => Set(value); }

    /// <summary>Además, LaTeX pasa el documento al dejar de escribir.</summary>
    public static bool CheckWithTex { get => Flag(true); set => Set(value); }

    /// <summary>El LaTeX de todos los documentos, y lo demás que guarda <see cref="TexSettings"/>.</summary>
    public static string Latex { get => Text(string.Empty); set => Set(value); }

    public static string LatexOfDocuments { get => Text(string.Empty); set => Set(value); }

    public static string LatexAllowed { get => Text(string.Empty); set => Set(value); }

    /// <summary>Con qué direcciones se conecta a Internet.</summary>
    public static AddressChoice Addresses { get => Choice(AddressChoice.Automatic); set => Set(value); }

    /// <summary>De qué canal llegan las versiones nuevas. Mientras no se elija, del mismo que esta.</summary>
    public static UpdateChannel Channel { get => Choice(AppVersion.Current.Channel); set => Set(value); }

    public static UpdateMode Updates { get => Choice(UpdateMode.Notify); set => Set(value); }

    /// <summary>Los fallos se cuentan, sin datos de nadie (<see cref="FaultReports"/>). Se cambia con <see cref="FaultReports.Answer"/>.</summary>
    public static ReportChoice Reports { get => Choice(ReportChoice.Ask); set => Set(value); }

    /// <summary>El aviso de versión nueva que se cerró: no vuelve a salir hasta que haya algo distinto que decir.</summary>
    public static string DismissedUpdate { get => Text(string.Empty); set => Set(value); }

    /// <summary>Los colores cambiados uno a uno, separados por comas; vacío el que no se cambió (<see cref="CodeColors.Set"/>).</summary>
    public static string CodeOwnColors { get => Text(string.Empty); set => Set(value); }

    /// <summary>Las faltas de ortografía se subrayan mientras se escribe.</summary>
    public static bool Spelling { get => Flag(true); set => Set(value); }

    /// <summary>La autocorrección: el interruptor de todo, cada regla y las palabras propias (pares separados por tabuladores).</summary>
    public static bool AutoCorrect { get => Flag(true); set => Set(value); }

    public static bool CorrectCapitals { get => Flag(true); set => Set(value); }

    public static bool CorrectQuotes { get => Flag(true); set => Set(value); }

    public static bool CorrectDashes { get => Flag(true); set => Set(value); }

    public static bool CorrectSymbols { get => Flag(true); set => Set(value); }

    public static bool CorrectLists { get => Flag(true); set => Set(value); }

    public static string CorrectWords { get => Text(string.Empty); set => Set(value); }

    /// <summary>Idioma de los documentos nuevos (<c>es-MX</c>); vacío, el del sistema.</summary>
    public static string Language { get => Text(string.Empty); set => Set(value); }

    /// <summary>Las páginas siguen al código de LaTeX mientras se escribe.</summary>
    public static bool Compile { get => Flag(true); set => Set(value); }

    /// <summary>El nombre que llevan los comentarios.</summary>
    public static string UserName { get => Text(Environment.UserName); set => Set(value); }

    /// <summary>Los PDF que se exportan llevan dentro su documento.</summary>
    public static PdfOriginalChoice PdfOriginal { get => Choice(PdfOriginalChoice.Ask); set => Set(value); }

    /// <summary>Los últimos márgenes puestos en Configurar página: superior, inferior, izquierdo y derecho en pulgadas, y 1 si son simétricos.</summary>
    public static string LastMargins { get => Text(string.Empty); set => Set(value); }

    /// <summary>Lee lo guardado; desde aquí, cada cambio se guarda.</summary>
    public static void Load()
    {
        _persists = true;
        try
        {
            if (!System.IO.File.Exists(File))
            {
                return;
            }

            foreach (var line in System.IO.File.ReadLines(File))
            {
                if (line.IndexOf('=', StringComparison.Ordinal) is > 0 and var at)
                {
                    Values[line[..at]] = line[(at + 1)..];
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Sin poder leerla, se empieza con la de siempre.
        }
    }

    private static string Text(string initial, [CallerMemberName] string key = "") => Values.GetValueOrDefault(key, initial);

    private static bool Flag(bool initial, [CallerMemberName] string key = "") => Values.TryGetValue(key, out var value) ? value == "1" : initial;

    private static T Choice<T>(T initial, [CallerMemberName] string key = "")
        where T : struct, Enum => Enum.TryParse<T>(Values.GetValueOrDefault(key), out var value) && Enum.IsDefined(value) ? value : initial;

    private static void Set(object value, [CallerMemberName] string key = "")
    {
        var text = value is bool flag ? flag ? "1" : "0" : value.ToString()!.ReplaceLineEndings(" ");
        if (Values.TryGetValue(key, out var old) && old == text)
        {
            return;
        }

        Values[key] = text;
        Changed?.Invoke(key);
        if (!_persists)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllLines(File, Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value}"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Sin poder guardarlo, vale para esta sesión.
        }
    }
}
