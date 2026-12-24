using Avalonia.Media;
using TeXSync.Formats.Latex;

namespace TeXSync.App;

/// <summary>Un juego de colores completo para el código: el fondo, lo escrito, sus niveles y las diferencias entre versiones.</summary>
/// <param name="Name">Cómo se elige.</param>
/// <param name="Ground">Fondo.</param>
/// <param name="Ink">Texto corriente.</param>
/// <param name="Command">Órdenes, como <c>\textbf</c>.</param>
/// <param name="Math">Lo que va entre signos de dólar.</param>
/// <param name="Comment">Comentarios y números de línea.</param>
/// <param name="Levels">Un color por nivel de la jerarquía, de fuera a dentro.</param>
/// <param name="Added">Fondo de una línea añadida; sus palabras nuevas lo llevan más fuerte.</param>
/// <param name="Removed">Fondo de una línea quitada.</param>
internal sealed record CodeTheme(string Name, Color Ground, Color Ink, Color Command, Color Math, Color Comment, Color[] Levels, Color Added, Color Removed)
{
    public bool IsDark => Ground.R + Ground.G + Ground.B < 384;
}

/// <summary>
/// Los colores del código LaTeX. Se elige un juego entero, como en un editor de programación, y cualquiera de sus colores se
/// puede cambiar por otro. «Como la app» es claro u oscuro según el tema de la ventana.
/// </summary>
internal static class CodeColors
{
    public const int Levels = 6;

    /// <summary>El juego que sigue al tema de la app.</summary>
    public const string Automatic = "Como la app";

    private static readonly CodeTheme Day = Theme("TeXSync claro", "#FFFFFF #141828 #0F766E #A83A0B #5F667C", "#1E40AF #0F766E #B8420E #7C3AAD #A3265B #5B6B12", "#D9F5DF", "#FFE0E3");
    private static readonly CodeTheme Night = Theme("TeXSync oscuro", "#171D2C #E9EDF8 #5FD0C3 #FFAB7D #A3AECB", "#9BB8FF #5FD0C3 #FFAB7D #CBA6F7 #FF9CBF #C6D568", "#1D4030", "#54262F");

    /// <summary>Los juegos: los de TeXSync, los pensados para el daltonismo y los más conocidos de los editores.</summary>
    public static readonly CodeTheme[] All =
    [
        Day,
        Night,
        // Azul y naranja en vez de verde y rojo, con los niveles de Okabe e Ito.
        Theme("Daltonismo claro", "#FFFFFF #141828 #005B96 #A04000 #5F667C", "#005B96 #A04000 #00694E #8F3D70 #6B5900 #2B2B2B", "#D6E8FF", "#FFE3CC"),
        Theme("Daltonismo oscuro", "#14181F #F0F2F5 #6CC5F5 #F5A623 #AAB3C2", "#6CC5F5 #F5A623 #3FD6A8 #EFA0CB #F0E442 #FFFFFF", "#17395C", "#5A3510"),
        Theme("GitHub claro", "#FFFFFF #1F2328 #0550AE #8250DF #59636E", "#0550AE #116329 #953800 #8250DF #A40E26 #6E7781", "#DAFBE1", "#FFEBE9"),
        Theme("GitHub oscuro", "#0D1117 #E6EDF3 #79C0FF #D2A8FF #8B949E", "#79C0FF #7EE787 #FFA657 #D2A8FF #FF7B72 #A5D6FF", "#12361F", "#4A1A1D"),
        Theme("Catppuccin Latte", "#EFF1F5 #4C4F69 #1E66F5 #8839EF #7C7F93", "#1E66F5 #179299 #FE640B #8839EF #D20F39 #40A02B", "#D3EBCF", "#F5D0D8"),
        Theme("Catppuccin Mocha", "#1E1E2E #CDD6F4 #89B4FA #CBA6F7 #7F849C", "#89B4FA #94E2D5 #FAB387 #CBA6F7 #F38BA8 #A6E3A1", "#2B4237", "#4E2F41"),
        Theme("Dracula", "#282A36 #F8F8F2 #FF79C6 #BD93F9 #6272A4", "#8BE9FD #50FA7B #FFB86C #BD93F9 #FF79C6 #F1FA8C", "#26503A", "#5C2E3A"),
        Theme("Nord", "#2E3440 #ECEFF4 #88C0D0 #B48EAD #7B88A1", "#88C0D0 #A3BE8C #D08770 #B48EAD #EBCB8B #8FBCBB", "#3F5247", "#5A3E48"),
        Theme("Solarized claro", "#FDF6E3 #586E75 #268BD2 #6C71C4 #93A1A1", "#268BD2 #2AA198 #CB4B16 #6C71C4 #D33682 #859900", "#E6EBC2", "#F9DCCF"),
        Theme("Solarized oscuro", "#002B36 #93A1A1 #268BD2 #6C71C4 #586E75", "#268BD2 #2AA198 #CB4B16 #6C71C4 #D33682 #859900", "#063D2E", "#3C2529"),
        Theme("Gruvbox", "#282828 #EBDBB2 #8EC07C #D3869B #928374", "#83A598 #8EC07C #FE8019 #D3869B #FB4934 #FABD2F", "#3D4A22", "#57302A"),
        Theme("One Dark", "#282C34 #ABB2BF #61AFEF #C678DD #7F848E", "#61AFEF #98C379 #D19A66 #C678DD #E06C75 #E5C07B", "#31483A", "#55343B"),
        Theme("Monokai", "#272822 #F8F8F2 #F92672 #AE81FF #88846F", "#66D9EF #A6E22E #FD971F #AE81FF #F92672 #E6DB74", "#3B4F1E", "#5E2538"),
    ];

    /// <summary>Lo que se colorea además de los niveles.</summary>
    public static readonly string[] Parts = ["Órdenes", "Fórmulas", "Comentarios"];

    /// <summary>El juego de ahora.</summary>
    public static CodeTheme Current => Named(Settings.CodePalette);

    /// <summary>Un juego por su nombre; el automático toma el fondo y la letra del tema de la app.</summary>
    public static CodeTheme Named(string name)
    {
        if (All.FirstOrDefault(t => t.Name == name) is { } chosen)
        {
            return chosen;
        }

        var app = AppTheme.Current;
        return (app.IsDark ? Night : Day) with { Ground = app.Card, Ink = app.Ink, Comment = app.Sub };
    }

    /// <summary>El color de un nivel, legible sobre su fondo.</summary>
    public static Color Level(int level, CodeTheme? theme = null) => Readable((theme is null ? Own(level % Levels) : null) ?? (theme ?? Current).Levels[level % Levels], theme ?? Current);

    /// <summary>El color de una de las <see cref="Parts"/>.</summary>
    public static Color Part(int part, CodeTheme? theme = null)
    {
        var colors = theme ?? Current;
        return Readable((theme is null ? Own(Levels + part) : null) ?? part switch { 0 => colors.Command, 1 => colors.Math, _ => colors.Comment }, colors, part == 2 ? 3.5 : 4.5);
    }

    /// <summary>El fondo de lo que cambió dentro de una línea: el de su línea, más cerca del texto.</summary>
    public static Color Strong(Color ground, CodeTheme theme) => Mix(ground, ground.G >= ground.R && ground.G >= ground.B ? Color.Parse("#22A652") : ground.B > ground.R ? Color.Parse("#2F80ED") : ground.G > ground.B + 20 ? Color.Parse("#E8791A") : Color.Parse("#E5484D"), theme.IsDark ? 0.42 : 0.3);

    /// <summary>El subrayado de un problema, que se vea sobre el fondo del preset.</summary>
    public static Color Problem(LatexSeverity severity) => Readable(Color.Parse(severity switch { LatexSeverity.Error => "#E5484D", LatexSeverity.Warning => "#D98200", _ => "#4F7DF0" }), Current);

    public static bool AnyOwn => Settings.CodeOwnColors.Length > 0;

    /// <summary>Cambia un color (primero los niveles y luego las partes) por uno propio.</summary>
    public static void Set(int index, Color color)
    {
        var all = Settings.CodeOwnColors.Split(',');
        Array.Resize(ref all, Levels + Parts.Length);
        all[index] = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        Settings.CodeOwnColors = string.Join(',', all);
    }

    private static Color? Own(int index) =>
        Settings.CodeOwnColors.Split(',').ElementAtOrDefault(index) is { Length: > 0 } text && Color.TryParse(text, out var color) ? color : null;

    /// <summary>Un color que no se leería sobre su fondo se acerca al del texto lo justo.</summary>
    internal static Color Readable(Color color, CodeTheme theme, double contrast = 4.5)
    {
        for (var step = 0; step <= 10; step++)
        {
            var mixed = Mix(color, theme.Ink, step / 10d);
            if (Contrast(mixed, theme.Ground) >= contrast)
            {
                return mixed;
            }
        }

        return theme.Ink;
    }

    internal static double Contrast(Color one, Color other)
    {
        double a = Light(one), b = Light(other);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);

        static double Light(Color color)
        {
            return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));

            static double Channel(byte value) => value / 255d is var v && v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
    }

    private static Color Mix(Color from, Color to, double amount)
    {
        return Color.FromRgb(One(from.R, to.R), One(from.G, to.G), One(from.B, to.B));

        byte One(byte a, byte b) => (byte)Math.Round(a + ((b - a) * amount));
    }

    private static CodeTheme Theme(string name, string colors, string levels, string added, string removed)
    {
        var parts = Parse(colors);
        return new CodeTheme(name, parts[0], parts[1], parts[2], parts[3], parts[4], Parse(levels), Color.Parse(added), Color.Parse(removed));

        static Color[] Parse(string text) => [.. text.Split(' ').Select(Color.Parse)];
    }
}
