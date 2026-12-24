using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace TeXSync.App;

/// <summary>
/// Tema de la interfaz: los únicos colores de la ventana. Los controles los usan como recursos dinámicos (CanvasBrush,
/// InkBrush...), así que un tema nuevo son solo valores y cambiar de tema no reconstruye la ventana. El degradado de la
/// marca y el color de cada formato no dependen del tema elegido, solo de si es claro u oscuro. La elección se guarda en
/// <c>%APPDATA%/TeXSync/tema.txt</c>.
/// </summary>
/// <param name="Canvas">Fondo de la ventana, detrás de las páginas.</param>
/// <param name="Card">Superficies: la cinta, los paneles y la barra de estado.</param>
/// <param name="Soft">Lo que está bajo el puntero.</param>
/// <param name="Ink">Texto.</param>
/// <param name="Sub">Texto secundario.</param>
/// <param name="Line">Bordes y separadores.</param>
/// <param name="Pick">Lo elegido o activado.</param>
/// <param name="Blue">El azul de la marca legible sobre las superficies: iconos, vínculos y foco.</param>
internal sealed record AppTheme(
    string Name,
    ThemeVariant Variant,
    Color Canvas,
    Color Card,
    Color Soft,
    Color Ink,
    Color Sub,
    Color Line,
    Color Pick,
    Color Blue)
{
    public static readonly AppTheme[] All =
    [
        new("Claro", ThemeVariant.Light, Color.Parse("#ECEEF2"), Color.Parse("#FFFFFF"), Color.Parse("#F2F4F7"), Color.Parse("#141828"), Color.Parse("#555C72"), Color.Parse("#D8DCE5"), Color.Parse("#E3E9FB"), Color.Parse("#1E40AF")),
        new("Grafito", ThemeVariant.Dark, Color.Parse("#1A1918"), Color.Parse("#272624"), Color.Parse("#34322F"), Color.Parse("#EFEDE8"), Color.Parse("#B8B3AA"), Color.Parse("#454139"), Color.Parse("#4A4133"), Color.Parse("#A9C1FF")),
        new("Noche", ThemeVariant.Dark, Color.Parse("#0D111C"), Color.Parse("#171D2C"), Color.Parse("#222A3D"), Color.Parse("#E9EDF8"), Color.Parse("#A3AECB"), Color.Parse("#2E3850"), Color.Parse("#253763"), Color.Parse("#9BB8FF")),
        new("Sepia", ThemeVariant.Light, Color.Parse("#F3EAD8"), Color.Parse("#FBF5E7"), Color.Parse("#F1E7D2"), Color.Parse("#30261A"), Color.Parse("#6A5A41"), Color.Parse("#D6C7A8"), Color.Parse("#ECDCB8"), Color.Parse("#1E40AF")),
    ];

    /// <summary>Los azules del icono, del más oscuro al más claro.</summary>
    public static readonly Color[] BrandColors = [Color.Parse("#050A1D"), Color.Parse("#0C1A50"), Color.Parse("#1A3AA6"), Color.Parse("#4672EA")];

    /// <summary>El degradado de la barra del título y del panel Archivo.</summary>
    private static readonly GradientStops Brand = [new(BrandColors[0], 0), new(BrandColors[1], 0.45), new(BrandColors[2], 1)];

    private static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TeXSync", "tema.txt");

    /// <summary>El tema aplicado.</summary>
    public static AppTheme Current { get; private set; } = All[0];

    /// <summary>Tema guardado o, si no hay ninguno, el claro.</summary>
    public static AppTheme Saved()
    {
        try
        {
            var name = File.Exists(SettingsFile) ? File.ReadAllText(SettingsFile).Trim() : null;
            return All.FirstOrDefault(t => t.Name == name) ?? All[0];
        }
        catch (IOException)
        {
            return All[0];
        }
        catch (UnauthorizedAccessException)
        {
            return All[0];
        }
    }

    /// <summary>El degradado de la marca, de izquierda a derecha o de arriba abajo.</summary>
    public static LinearGradientBrush Gradient(bool vertical) => new()
    {
        StartPoint = RelativePoint.TopLeft,
        EndPoint = vertical ? new RelativePoint(0, 1, RelativeUnit.Relative) : new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops = Brand,
    };

    /// <summary>Pone los colores del tema en toda la aplicación.</summary>
    public void Apply(Application application)
    {
        Current = this;
        application.RequestedThemeVariant = Variant;
        var dark = Variant == ThemeVariant.Dark;
        var resources = application.Resources;
        resources["TitleBarBrush"] = Gradient(vertical: false);
        resources["FileNavBrush"] = Gradient(vertical: true);
        foreach (var (key, color) in new[]
        {
            ("CanvasBrush", Canvas), ("CardBrush", Card), ("SoftBrush", Soft), ("InkBrush", Ink), ("SubBrush", Sub), ("LineBrush", Line), ("PickBrush", Pick), ("BlueBrush", Blue),
            ("WordBrush", Color.Parse(dark ? "#9BB8FF" : "#1E40AF")),
            ("LatexBrush", Color.Parse(dark ? "#5FD0C3" : "#0F766E")),
            ("SlidesBrush", Color.Parse(dark ? "#FFAB7D" : "#B8420E")),
            ("PdfBrush", Color.Parse(dark ? "#FF9C94" : "#B3261E")),

            // Los menús, sobre la misma superficie que la cinta.
            ("MenuFlyoutPresenterBackground", Card), ("MenuFlyoutPresenterBorderBrush", Line),
            ("MenuFlyoutItemBackgroundPointerOver", Pick), ("MenuFlyoutItemBackgroundPressed", Pick),

            // El marco del foco con el teclado, en todos los controles.
            ("SystemControlFocusVisualPrimaryBrush", Blue),
            ("SystemControlFocusVisualSecondaryBrush", Card),
        })
        {
            resources[key] = new SolidColorBrush(color);
        }
    }

    /// <summary>Aplica el tema y lo guarda para la próxima vez.</summary>
    public void Choose(Application application)
    {
        Apply(application);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, Name);
        }
        catch (IOException)
        {
            // Sin poder guardarlo, el tema vale para esta sesión.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
