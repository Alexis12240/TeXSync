using Avalonia;
using Avalonia.Media;

namespace TeXSync.Rendering;

/// <summary>
/// La fuente de los emoji. Sin decirla, Avalonia toma la primera ya cargada que los tenga: tras abrir un documento con
/// Segoe UI Symbol, todos los emoji salían en blanco y negro.
/// </summary>
public static class EmojiFont
{
    public static AppBuilder WithEmojiFont(this AppBuilder builder) => builder.With(new FontManagerOptions
    {
        FontFallbacks =
        [
            new FontFallback
            {
                FontFamily = new FontFamily(OperatingSystem.IsWindows() ? "Segoe UI Emoji" : OperatingSystem.IsMacOS() ? "Apple Color Emoji" : "Noto Color Emoji"),
                UnicodeRange = UnicodeRange.Parse("U+1F300-1FAFF"),
            },
        ],
    });
}
