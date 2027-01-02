using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace TeXSync.App;

/// <summary>El color de la app: el degradado de la barra y del inicio, y el azul (o el color que sea) de lo elegido.</summary>
/// <param name="Stops">Del más oscuro al más claro.</param>
/// <param name="Light">Legible sobre los temas claros.</param>
/// <param name="Dark">Legible sobre los oscuros.</param>
/// <param name="LightPick">Lo elegido en los temas claros; <c>null</c>, el del tema.</param>
internal sealed record AppAccent(string Name, Color[] Stops, Color Light, Color Dark, Color? LightPick, Color? DarkPick)
{
    public static readonly AppAccent[] All =
    [
        new("Azul del icono", Colors("#050A1D", "#0C1A50", "#1A3AA6", "#4672EA"), Color.Parse("#1E40AF"), Color.Parse("#9BB8FF"), null, null),
        new("Petróleo", Colors("#03151A", "#063642", "#0A5F6D", "#2F9AA5"), Color.Parse("#0A5F6D"), Color.Parse("#7FD3DC"), Color.Parse("#D8ECEE"), Color.Parse("#24444A")),
        new("Violeta", Colors("#0B0620", "#23115A", "#4527A0", "#8063E6"), Color.Parse("#4527A0"), Color.Parse("#BFAEFF"), Color.Parse("#E7E1FA"), Color.Parse("#3B3162")),
        new("Vino", Colors("#19050F", "#470E2A", "#86204C", "#CB5B86"), Color.Parse("#86204C"), Color.Parse("#FFA9C6"), Color.Parse("#F7DFE8"), Color.Parse("#52283A")),
        new("Carbón", Colors("#0B0C0F", "#22252D", "#444A59", "#868DA0"), Color.Parse("#3A4150"), Color.Parse("#C9CEDB"), Color.Parse("#E0E3EA"), Color.Parse("#3C404B")),
    ];

    /// <summary>El de los botones principales, igual en todos los temas.</summary>
    public Color Brand => this == All[0] ? Light : Stops[2];

    private static Color[] Colors(params string[] colors) => [.. colors.Select(Color.Parse)];
}

/// <summary>
/// Tema de la interfaz: los únicos colores de la ventana. Los controles los usan como recursos dinámicos (CanvasBrush,
/// InkBrush...), así que un tema nuevo son solo valores y cambiar de tema no reconstruye la ventana. El color de cada
/// formato no depende del tema elegido, solo de si es claro u oscuro; el de la app se elige aparte (<see cref="AppAccent"/>).
/// </summary>
/// <param name="Canvas">Fondo de la ventana, detrás de las páginas.</param>
/// <param name="Card">Superficies: la cinta, los paneles y la barra de estado.</param>
/// <param name="Soft">Lo que está bajo el puntero.</param>
/// <param name="Ink">Texto.</param>
/// <param name="Sub">Texto secundario.</param>
/// <param name="Line">Bordes y separadores.</param>
/// <param name="Pick">Lo elegido o activado.</param>
/// <param name="Paper">La hoja, si también se oscurece.</param>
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
    Color Paper)
{
    /// <summary>El tema que sigue al de Windows: claro de día y Noche en oscuro.</summary>
    public const string System = "Sistema";

    public static readonly AppTheme[] All =
    [
        new("Claro", ThemeVariant.Light, Color.Parse("#ECEEF2"), Color.Parse("#FFFFFF"), Color.Parse("#F2F4F7"), Color.Parse("#141828"), Color.Parse("#555C72"), Color.Parse("#D8DCE5"), Color.Parse("#E3E9FB"), Colors.White),
        new("Niebla", ThemeVariant.Light, Color.Parse("#D5DCE6"), Color.Parse("#F4F7FB"), Color.Parse("#E4EAF2"), Color.Parse("#17202F"), Color.Parse("#4D5B71"), Color.Parse("#C3CDDA"), Color.Parse("#D3E0F5"), Colors.White),
        new("Papel", ThemeVariant.Light, Color.Parse("#E6DBC5"), Color.Parse("#FBF5E7"), Color.Parse("#F1E7D2"), Color.Parse("#30261A"), Color.Parse("#6A5A41"), Color.Parse("#D6C7A8"), Color.Parse("#ECDCB8"), Colors.White),
        new("Pizarra", ThemeVariant.Dark, Color.Parse("#2A303B"), Color.Parse("#363D4A"), Color.Parse("#414957"), Color.Parse("#EDF0F5"), Color.Parse("#BDC5D3"), Color.Parse("#4F5868"), Color.Parse("#33425C"), Color.Parse("#3C4452")),
        new("Grafito", ThemeVariant.Dark, Color.Parse("#1A1918"), Color.Parse("#272624"), Color.Parse("#34322F"), Color.Parse("#EFEDE8"), Color.Parse("#B8B3AA"), Color.Parse("#454139"), Color.Parse("#4A4133"), Color.Parse("#262930")),
        new("Noche", ThemeVariant.Dark, Color.Parse("#0D111C"), Color.Parse("#171D2C"), Color.Parse("#222A3D"), Color.Parse("#E9EDF8"), Color.Parse("#A3AECB"), Color.Parse("#2E3850"), Color.Parse("#253763"), Color.Parse("#1C2334")),
        new("Contraste", ThemeVariant.Dark, Color.Parse("#000000"), Color.Parse("#0B0B0C"), Color.Parse("#212124"), Color.Parse("#FFFFFF"), Color.Parse("#DCDCE2"), Color.Parse("#8B8B95"), Color.Parse("#1F3A8F"), Color.Parse("#0B0B0C")),
    ];

    /// <summary>El tema aplicado.</summary>
    public static AppTheme Current { get; private set; } = All[0];

    /// <summary>El color aplicado.</summary>
    public static AppAccent Accent { get; private set; } = AppAccent.All[0];

    /// <summary>
    /// Se produce con los colores ya puestos, sea cual sea el cambio. El aviso de Avalonia, <c>ActualThemeVariantChanged</c>, solo
    /// llega al pasar de claro a oscuro o al revés: de Claro a Papel, o de un color de la app a otro, no dice nada.
    /// </summary>
    private static event Action? Applied;

    /// <summary>Cuántas veces cambiaron los colores: lo que no estaba a la vista sabe así si se quedó atrás.</summary>
    private static int _version;

    /// <summary>Los colores puestos en la aplicación; se cambian todos a la vez.</summary>
    private static ResourceDictionary? _colors;

    public bool IsDark => Variant == ThemeVariant.Dark;

    /// <summary>Pone el tema elegido y lo mantiene al día cuando cambia la configuración o el tema de Windows.</summary>
    public static void Follow(Application application)
    {
        ApplyChosen(application);
        Settings.Changed += key =>
        {
            if (key is nameof(Settings.Theme) or nameof(Settings.Accent))
            {
                ApplyChosen(application);
            }
        };
        if (application.PlatformSettings is { } platform)
        {
            platform.ColorValuesChanged += (_, _) => ApplyChosen(application);
        }
    }

    /// <summary>
    /// Para lo que toma los colores del tema al dibujarse o al hacerse, y no como recurso dinámico: se pone al día con cada cambio
    /// mientras está en la ventana, y al volver a ella si cambiaron mientras tanto.
    /// </summary>
    public static void Follow(Control control, Action update)
    {
        var seen = _version;
        control.AttachedToVisualTree += (_, _) =>
        {
            Applied += Update;
            if (seen != _version)
            {
                Update();
            }
        };
        control.DetachedFromVisualTree += (_, _) => Applied -= Update;

        void Update()
        {
            seen = _version;
            update();
        }
    }

    /// <summary>El degradado de la marca, de izquierda a derecha o de arriba abajo.</summary>
    public static LinearGradientBrush Gradient(bool vertical) => new()
    {
        StartPoint = RelativePoint.TopLeft,
        EndPoint = vertical ? new RelativePoint(0, 1, RelativeUnit.Relative) : new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops = [new(Accent.Stops[0], 0), new(Accent.Stops[1], 0.45), new(Accent.Stops[2], 1)],
    };

    /// <summary>El tema de este nombre; con el del sistema, el que toque ahora.</summary>
    public static AppTheme Named(string name, bool systemIsDark) =>
        All.FirstOrDefault(t => t.Name == name) ?? All.First(t => t.Name == (systemIsDark ? "Noche" : "Claro"));

    private static void ApplyChosen(Application application) =>
        Named(Settings.Theme, application.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Dark)
            .Apply(application, AppAccent.All.FirstOrDefault(a => a.Name == Settings.Accent));

    /// <summary>Pone los colores del tema en toda la aplicación.</summary>
    public void Apply(Application application, AppAccent? accent = null)
    {
        Current = this;
        Accent = accent ?? AppAccent.All[0];
        application.RequestedThemeVariant = Variant;
        var dark = IsDark;
        var blue = dark ? Accent.Dark : Accent.Light;
        var pick = (dark ? Accent.DarkPick : Accent.LightPick) ?? Pick;
        var strong = Name is "Pizarra"; // Su fondo es más claro que el de los demás oscuros.
        var deep = Name is "Niebla" or "Papel";
        var off = Mix(Card, Sub, 0.68);

        // En un diccionario nuevo que se pone de una vez: cada color suelto haría buscar otra vez los suyos a toda la ventana.
        var resources = new ResourceDictionary();
        resources["TitleBarBrush"] = Gradient(vertical: false);
        resources["FileNavBrush"] = Gradient(vertical: true);
        resources["SideBrush"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.2, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.8, 1, RelativeUnit.Relative),
            GradientStops = [new(Accent.Stops[0], 0), new(Accent.Stops[2], 0.7), new(Accent.Stops[3], 1)],
        };
        if (application.Styles.OfType<FluentTheme>().FirstOrDefault() is { } fluent && fluent.Palettes.TryGetValue(Variant, out var palette))
        {
            palette.Accent = Accent == AppAccent.All[0] ? Color.Parse(dark ? "#4672EA" : "#1E40AF") : dark ? Accent.Stops[3] : Accent.Stops[2];
        }

        foreach (var (key, color) in new[]
        {
            ("CanvasBrush", Canvas), ("CardBrush", Card), ("SoftBrush", Soft), ("InkBrush", Ink), ("SubBrush", Sub), ("LineBrush", Line), ("PickBrush", pick), ("PickOverBrush", Mix(pick, blue, 0.16)), ("BlueBrush", blue),
            ("BrandBrush", Accent.Brand), ("BrandOverBrush", Mix(Accent.Brand, Colors.White, 0.12)),
            ("WordBrush", strong ? Color.Parse("#BDD2FF") : Color.Parse(dark ? "#9BB8FF" : "#1E40AF")),
            ("LatexBrush", strong ? Color.Parse("#86E3D7") : deep ? Color.Parse("#0A5A54") : Color.Parse(dark ? "#5FD0C3" : "#0F766E")),
            ("SlidesBrush", strong ? Color.Parse("#FFC09C") : deep ? Color.Parse("#93330A") : Color.Parse(dark ? "#FFAB7D" : "#B8420E")),
            ("PdfBrush", strong ? Color.Parse("#FFB4AD") : deep ? Color.Parse("#A01D16") : Color.Parse(dark ? "#FF9C94" : "#B3261E")),

            // Lo que hay que revisar.
            ("ErrorBrush", Color.Parse(dark ? "#FF9088" : "#C2261B")), ("WarningBrush", Color.Parse(dark ? "#FFC266" : "#8F5000")),

            // Los menús, sobre la misma superficie que la cinta.
            ("MenuFlyoutPresenterBackground", Card), ("MenuFlyoutPresenterBorderBrush", Line), ("FlyoutPresenterBackground", Card), ("FlyoutBorderThemeBrush", Line),
            ("MenuFlyoutItemBackgroundPointerOver", pick), ("MenuFlyoutItemBackgroundPressed", pick),

            // Las cajas de texto: su fondo no se vuelve negro al escribir, y lo que dice qué va en ellas se lee.
            ("TextControlBackground", Card), ("TextControlBackgroundPointerOver", Card), ("TextControlBackgroundFocused", Card),
            ("TextControlForeground", Ink), ("TextControlForegroundPointerOver", Ink), ("TextControlForegroundFocused", Ink),
            ("TextControlBorderBrush", Mix(Card, Sub, 0.6)), ("TextControlBorderBrushPointerOver", Sub),
            ("TextControlPlaceholderForeground", Sub), ("TextControlPlaceholderForegroundPointerOver", Sub), ("TextControlPlaceholderForegroundFocused", Sub),

            // Las listas desplegables, como las cajas de texto.
            ("ComboBoxBackground", Card), ("ComboBoxBackgroundPointerOver", Card), ("ComboBoxBackgroundPressed", Soft), ("ComboBoxForeground", Ink),
            ("ComboBoxBorderBrush", Mix(Card, Sub, 0.6)), ("ComboBoxBorderBrushPointerOver", Sub), ("ComboBoxBorderBrushPressed", Sub),
            ("ComboBoxDropDownBackground", Card), ("ComboBoxDropDownBorderBrush", Line),
            ("ComboBoxItemBackgroundPointerOver", Soft), ("ComboBoxItemBackgroundPressed", Soft), ("ComboBoxItemBackgroundSelected", pick), ("ComboBoxItemBackgroundSelectedPointerOver", pick), ("ComboBoxItemBackgroundSelectedPressed", pick),
            ("ComboBoxItemForeground", Ink), ("ComboBoxItemForegroundPointerOver", Ink), ("ComboBoxItemForegroundPressed", Ink), ("ComboBoxItemForegroundSelected", Ink), ("ComboBoxItemForegroundSelectedPointerOver", Ink), ("ComboBoxItemForegroundSelectedPressed", Ink),

            // Un campo que ahora no se puede usar se queda en la superficie, sin el gris opaco de Fluent.
            ("TextControlBackgroundDisabled", Soft), ("ComboBoxBackgroundDisabled", Soft), ("RepeatButtonBackgroundDisabled", Soft),
            ("TextControlBorderBrushDisabled", Line), ("ComboBoxBorderBrushDisabled", Line), ("RepeatButtonBorderBrushDisabled", Line),

            // Lo seleccionado en el código deja leer sus colores.
            ("CodeSelectionBrush", Color.FromArgb(0x48, blue.R, blue.G, blue.B)),
            ("ScrollThumbBrush", Mix(Canvas, Sub, 0.62)),

            // Lo que ahora no se puede usar se ve apagado, pero se lee.
            ("ButtonForegroundDisabled", off), ("ToggleButtonForegroundDisabled", off), ("ToggleButtonForegroundCheckedDisabled", off), ("ComboBoxForegroundDisabled", off),
            ("MenuFlyoutItemForegroundDisabled", off), ("TextControlForegroundDisabled", off), ("RepeatButtonForegroundDisabled", off), ("CheckBoxForegroundUncheckedDisabled", off), ("CheckBoxForegroundCheckedDisabled", off),

            // El marco del foco con el teclado, en todos los controles.
            ("SystemControlFocusVisualPrimaryBrush", blue),
            ("SystemControlFocusVisualSecondaryBrush", Card),
        })
        {
            resources[key] = new SolidColorBrush(color);
        }

        var merged = application.Resources.MergedDictionaries;
        if (_colors is not null && merged.IndexOf(_colors) is >= 0 and var place)
        {
            merged[place] = resources;
        }
        else
        {
            merged.Add(resources);
        }

        _colors = resources;
        _version++;
        Applied?.Invoke();

        static Color Mix(Color from, Color to, double part) => Color.FromRgb(Between(from.R, to.R, part), Between(from.G, to.G, part), Between(from.B, to.B, part));
        static byte Between(byte from, byte to, double part) => (byte)Math.Round(from + ((to - from) * part));
    }
}
