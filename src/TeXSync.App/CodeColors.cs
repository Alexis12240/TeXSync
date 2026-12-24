using Avalonia.Media;

namespace TeXSync.App;

/// <summary>
/// Los colores del código LaTeX: uno para cada nivel de la jerarquía, que se repiten al acabarse, y los de las órdenes, las
/// fórmulas y los comentarios. Salen del conjunto elegido y cada uno se puede cambiar por otro.
/// </summary>
internal static class CodeColors
{
    public const int Levels = 6;

    /// <summary>Un conjunto de colores para los niveles, sobre fondo claro y sobre oscuro.</summary>
    public sealed record Palette(string Name, string[] Light, string[] Dark);

    public static readonly Palette[] Palettes =
    [
        new("TeXSync", ["#1E40AF", "#0F766E", "#B8420E", "#7C3AAD", "#A3265B", "#5B6B12"], ["#9BB8FF", "#5FD0C3", "#FFAB7D", "#CBA6F7", "#FF9CBF", "#C6D568"]),
        new("Arcoíris", ["#C42B2B", "#B45309", "#7A6A00", "#15803D", "#1D5FD1", "#7E22CE"], ["#FF8F8F", "#FFB45C", "#F2DB5E", "#7FE09A", "#86B6FF", "#D3A1FF"]),
        new("Suave", ["#46618F", "#4C7771", "#8D6243", "#75608F", "#8C5A70", "#6B7048"], ["#B3C3E3", "#A9CFC9", "#E0BFA5", "#CBBBDD", "#DDB6C6", "#C8CCA6"]),
        // Los de Okabe e Ito, ajustados para leerse: se distinguen también con daltonismo.
        new("Alto contraste entre niveles", ["#005B96", "#A04000", "#00694E", "#8F3D70", "#6B5900", "#2B2B2B"], ["#6CC5F5", "#F5A623", "#3FD6A8", "#EFA0CB", "#F0E442", "#FFFFFF"]),
    ];

    /// <summary>Lo que se colorea además de los niveles, con el color que lleva si no se cambia.</summary>
    public static readonly (string Name, string Brush)[] Parts = [("Órdenes", "LatexBrush"), ("Fórmulas", "SlidesBrush"), ("Comentarios", "SubBrush")];

    private static Palette Chosen => Palettes.FirstOrDefault(p => p.Name == Settings.CodePalette) ?? Palettes[0];

    /// <summary>El color de un nivel, legible sobre el tema de ahora.</summary>
    public static Color Level(int level)
    {
        var i = level % Levels;
        return Own(i) is { } own ? Readable(own) : Color.Parse((AppTheme.Current.IsDark ? Chosen.Dark : Chosen.Light)[i]);
    }

    /// <summary>El color elegido para una de las <see cref="Parts"/>; <c>null</c>, el del tema.</summary>
    public static Color? Part(int part) => Own(Levels + part) is { } own ? Readable(own) : null;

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

    /// <summary>Un color propio sirve en todos los temas: si no se leería sobre este fondo, se acerca al del texto lo justo.</summary>
    internal static Color Readable(Color color)
    {
        var (ground, ink) = (AppTheme.Current.Card, AppTheme.Current.Ink);
        for (var step = 0; step <= 10; step++)
        {
            var mixed = Color.FromRgb(Mix(color.R, ink.R), Mix(color.G, ink.G), Mix(color.B, ink.B));
            double a = Light(mixed), b = Light(ground);
            if ((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) >= 4.5)
            {
                return mixed;
            }

            byte Mix(byte from, byte to) => (byte)(from + ((to - from) * step / 10));
        }

        return ink;

        static double Light(Color color)
        {
            return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));

            static double Channel(byte value) => value / 255d is var v && v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
    }
}
