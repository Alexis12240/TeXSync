namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Los matices de Office que mezclan un color con blanco o con negro (<c>a:tint</c>, <c>a:shade</c>) se calculan con la
/// luz de cada canal y no con su valor sRGB, como se mide en PowerPoint.
/// </summary>
internal static class LinearColor
{
    /// <summary>Un canal con la parte <paramref name="amount"/> de su luz: el resto es negro.</summary>
    public static double Shade(double channel, double amount) => Encode(Decode(channel) * amount);

    /// <summary>Un canal con la parte <paramref name="amount"/> de su luz: el resto es blanco.</summary>
    public static double Tint(double channel, double amount) => Encode(1 - ((1 - Decode(channel)) * amount));

    /// <summary>Un color RGB hexadecimal con esta opacidad sobre otro.</summary>
    public static string Over(string color, string paper, double opacity)
    {
        var mixed = Convert.FromHexString(color).Zip(Convert.FromHexString(paper), (c, p) => (byte)Math.Round((c * opacity) + (p * (1 - opacity))));
        return Convert.ToHexString([.. mixed]);
    }

    /// <summary>La luz de un canal sRGB.</summary>
    public static double Decode(double value) => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);

    /// <summary>El canal sRGB que da esa luz.</summary>
    public static double Encode(double light) => light <= 0.0031308 ? light * 12.92 : (1.055 * Math.Pow(light, 1 / 2.4)) - 0.055;
}
