using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace TeXSync.Rendering;

/// <summary>
/// Espaciado, ancho y altura de las letras de un tramo de texto, en DIP. Avalonia solo espacia párrafos enteros: aquí se
/// componen las letras del tramo y se les cambia el avance antes de que la línea se corte.
/// </summary>
/// <param name="Spacing">Lo que se añade detrás de cada letra.</param>
/// <param name="Scale">Ancho de cada letra respecto al suyo.</param>
/// <param name="Raise">Lo que suben de la línea base.</param>
internal readonly record struct LetterMetrics(double Spacing, double Scale, double Raise)
{
    public static LetterMetrics None { get; } = new(0, 1, 0);

    /// <summary>
    /// El comienzo de <paramref name="text"/> ya compuesto con estas medidas, hasta donde dure su letra: lo que ella no tiene va
    /// con la que ponga el sistema. <c>null</c> si se compone como cualquier otro texto: un salto de línea o escritura de derecha a izquierda.
    /// </summary>
    public TextRun? Shape(ReadOnlyMemory<char> text, TextRunProperties properties)
    {
        var span = text.Span;
        if (span.IndexOf('\n') is >= 0 and var end)
        {
            span = span[..end];
        }

        if (span.IsEmpty || !Shapes(span))
        {
            return null;
        }

        var typeface = properties.Typeface.GlyphTypeface;
        var length = Covered(span, typeface);
        if (length == 0)
        {
            System.Text.Rune.DecodeFromUtf16(span, out var rune, out _);
            if (FontManager.Current.TryMatchCharacter(rune.Value, properties.Typeface.Style, properties.Typeface.Weight, properties.Typeface.Stretch, properties.Typeface.FontFamily, properties.CultureInfo, out var other))
            {
                typeface = other.GlyphTypeface;
                length = Covered(span, typeface);
            }

            length = length == 0 ? 1 : length;
            length += length < span.Length && char.IsLowSurrogate(span[length]) ? 1 : 0;
        }

        var buffer = TextShaper.Current.ShapeText(text[..length], new TextShaperOptions(typeface, properties.FontRenderingEmSize, 0, properties.CultureInfo, 0, 0, properties.FontFeatures));
        for (var i = 0; i < buffer.Length; i++)
        {
            var glyph = buffer[i];
            var last = i + 1 == buffer.Length || buffer[i + 1].GlyphCluster != glyph.GlyphCluster;
            buffer[i] = new GlyphInfo(glyph.GlyphIndex, glyph.GlyphCluster, Math.Max((glyph.GlyphAdvance * Scale) + (last ? Spacing : 0), 0), new Vector(glyph.GlyphOffset.X * Scale, glyph.GlyphOffset.Y - Raise));
        }

        return new ShapedTextRun(buffer, properties);
    }

    /// <summary>Verdadero si el texto se puede componer aquí: la escritura de derecha a izquierda la ordena Avalonia.</summary>
    public static bool Shapes(ReadOnlySpan<char> text) => !text.ContainsAnyInRange('\u0590', '\u08FF');

    private static int Covered(ReadOnlySpan<char> text, GlyphTypeface typeface)
    {
        var length = 0;
        while (length < text.Length && System.Text.Rune.DecodeFromUtf16(text[length..], out var rune, out var count) == System.Buffers.OperationStatus.Done
            && (typeface.CharacterToGlyphMap.ContainsGlyph(rune.Value) || System.Text.Rune.IsControl(rune) || System.Text.Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.Format))
        {
            length += count;
        }

        return length;
    }

    /// <summary>
    /// Dibuja las letras ensanchadas o estrechadas de una línea, que la línea deja en blanco: cada una en su sitio y con su
    /// ancho.
    /// </summary>
    public static void DrawScaled(DrawingContext context, TextLine line, Point origin)
    {
        var x = origin.X + line.Start;
        foreach (var run in line.TextRuns)
        {
            if (run is ShapedTextRun { Properties: ScaledRunProperties { Letters: { Scale: not 1 } letters, Ink: { } ink } } shaped)
            {
                var glyphs = new GlyphInfo[shaped.ShapedBuffer.Length];
                for (var i = 0; i < glyphs.Length; i++)
                {
                    var glyph = shaped.ShapedBuffer[i];
                    glyphs[i] = new GlyphInfo(glyph.GlyphIndex, glyph.GlyphCluster, glyph.GlyphAdvance / letters.Scale, new Vector(glyph.GlyphOffset.X / letters.Scale, glyph.GlyphOffset.Y));
                }

                using (context.PushTransform(Matrix.CreateScale(letters.Scale, 1) * Matrix.CreateTranslation(x, origin.Y + line.Baseline)))
                {
                    context.DrawGlyphRun(ink, new GlyphRun(shaped.ShapedBuffer.GlyphTypeface, shaped.ShapedBuffer.FontRenderingEmSize, shaped.Text, glyphs, default(Point), shaped.BidiLevel));
                }
            }

            x += run is DrawableTextRun drawable ? drawable.Size.Width : 0;
        }
    }
}
