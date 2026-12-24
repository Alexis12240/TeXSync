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
        new("TeXSync", ThemeVariant.Light, Color.Parse("#0F5C57"), Colors.White, Color.Parse("#F4F6F5"), Color.Parse("#1F2624"), Color.Parse("#E3E8E6"), Color.Parse("#0F766E")),
        new("Claro", ThemeVariant.Light, Color.Parse("#FBFCFC"), Color.Parse("#1F2624"), Color.Parse("#FBFCFC"), Color.Parse("#1F2624"), Color.Parse("#EEF1F0"), Color.Parse("#0F766E")),
        new("Grafito", ThemeVariant.Dark, Color.Parse("#2E3533"), Color.Parse("#EEF2F1"), Color.Parse("#3A4240"), Color.Parse("#EEF2F1"), Color.Parse("#555E5B"), Color.Parse("#5EC4B6")),
        new("Noche", ThemeVariant.Dark, Color.Parse("#151918"), Color.Parse("#EEF2F1"), Color.Parse("#1E2321"), Color.Parse("#EEF2F1"), Color.Parse("#0E1110"), Color.Parse("#5EC4B6")),
        new("Sepia", ThemeVariant.Light, Color.Parse("#7A5C3E"), Color.Parse("#FFF8EE"), Color.Parse("#F4ECE1"), Color.Parse("#3B2F24"), Color.Parse("#E7DCCB"), Color.Parse("#7A5C3E")),
    ];

    private static readonly string SettingsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TeXSync", "tema.txt");

    /// <summary>Tema guardado o, si no hay ninguno, el de TeXSync.</summary>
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
