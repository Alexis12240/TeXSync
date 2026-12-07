using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace TeXSync.App;

/// <summary>
/// Tema de la interfaz: colores de la barra de pestañas, de la cinta y del fondo de las páginas. Los controles
/// usan estos colores como recursos dinámicos, así que cambiar de tema no reconstruye la ventana. La elección se
/// guarda en <c>%APPDATA%/TeXSync/tema.txt</c>.
/// </summary>
internal sealed record AppTheme(
    string Name,
    ThemeVariant Variant,
    Color Header,
    Color HeaderText,
    Color Ribbon,
    Color RibbonText,
    Color Canvas,
    Color Accent)
{
    public static readonly AppTheme[] All =
    [
        new("Colorido", ThemeVariant.Light, Color.Parse("#2B579A"), Colors.White, Color.Parse("#F3F3F3"), Color.Parse("#262626"), Color.Parse("#E6E6E6"), Color.Parse("#2B579A")),
        new("Blanco", ThemeVariant.Light, Colors.White, Color.Parse("#262626"), Colors.White, Color.Parse("#262626"), Color.Parse("#F0F0F0"), Color.Parse("#2B579A")),
        new("Gris oscuro", ThemeVariant.Dark, Color.Parse("#444444"), Colors.White, Color.Parse("#525252"), Color.Parse("#F0F0F0"), Color.Parse("#6A6A6A"), Color.Parse("#8AB4F8")),
        new("Negro", ThemeVariant.Dark, Color.Parse("#1F1F1F"), Colors.White, Color.Parse("#292929"), Color.Parse("#F0F0F0"), Color.Parse("#141414"), Color.Parse("#8AB4F8")),
        new("Sepia", ThemeVariant.Light, Color.Parse("#7A5C3E"), Color.Parse("#FFF8EE"), Color.Parse("#F4ECE1"), Color.Parse("#3B2F24"), Color.Parse("#E7DCCB"), Color.Parse("#7A5C3E")),
    ];

    private static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TeXSync", "tema.txt");

    /// <summary>Tema guardado o, si no hay ninguno, el colorido.</summary>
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

    /// <summary>Aplica el tema a toda la aplicación y lo guarda para la próxima vez.</summary>
    public void Apply(Application application)
    {
        application.RequestedThemeVariant = Variant;
        var resources = application.Resources;
        resources["HeaderBrush"] = new SolidColorBrush(Header);
        resources["HeaderTextBrush"] = new SolidColorBrush(HeaderText);
        resources["HeaderHoverBrush"] = new SolidColorBrush(Color.FromArgb(0x33, HeaderText.R, HeaderText.G, HeaderText.B));
        resources["RibbonBrush"] = new SolidColorBrush(Ribbon);
        resources["RibbonTextBrush"] = new SolidColorBrush(RibbonText);
        resources["RibbonSeparatorBrush"] = new SolidColorBrush(Color.FromArgb(0x30, RibbonText.R, RibbonText.G, RibbonText.B));
        resources["CanvasBrush"] = new SolidColorBrush(Canvas);
        resources["AccentBrush"] = new SolidColorBrush(Accent);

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
