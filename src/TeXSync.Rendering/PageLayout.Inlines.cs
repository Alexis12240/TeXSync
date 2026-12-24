using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Casillas de formulario, guías de pronunciación y color de página de los documentos de Word.</summary>
internal sealed partial class PageLayout
{
    /// <summary>El color de la página, que la cubre entera.</summary>
    private ImmutableArray<Primitive> Colored(Rect page) => _document.PageColor is { } color
        ? [Draw(new Shape(Length.FromInches(page.Width / Units.DipPerInch), Length.FromInches(page.Height / Units.DipPerInch), []) { Fill = color }, page, -1)] : [];

    private sealed partial class TextBuilder
    {
        /// <summary>De derecha a izquierda: las distancias se miden desde la derecha y cada línea se coloca al otro lado.</summary>
        public bool RightToLeft { get; init; }

        /// <summary>
        /// Borde izquierdo de una línea de un párrafo de derecha a izquierda, cuya caja empieza a <paramref name="from"/> del borde
        /// derecho. Los espacios del final, que caen a la izquierda, quedan fuera de la caja.
        /// </summary>
        private double Mirror(TextLine line, double from, double? box)
        {
            var room = box ?? Math.Max(_body, line.WidthIncludingTrailingWhitespace);
            var spaces = line.WidthIncludingTrailingWhitespace - line.Width;
            var x = alignment switch
            {
                ParagraphAlignment.Left => 0,
                ParagraphAlignment.Center => (room - line.Width) / 2,
                _ => room - line.Width,
            };
            return width - from - room + x - spaces - line.Start;
        }

        /// <summary>Alto de un renglón de Word con Arial, respecto a su tamaño, y la parte que queda sobre la línea base.</summary>
        private const double BoxAdvance = 1.149, BoxAscent = 0.937;

        /// <summary>
        /// Casilla de un formulario. Medido en Word: ocupa un cuadrado de lado el alto de su letra (como Arial, sea cual sea) y su
        /// trazo queda dentro, a un punto de arriba y de la izquierda y a algo más de los otros lados.
        /// </summary>
        public void AppendCheckBox(FormCheckBox box, int length, RunFormat format)
        {
            var size = Units.FromPoints(Scaled(box.Size ?? format.Size ?? style.FontSize, Scale));
            var brush = Units.Brush(format.Color) ?? _foreground;
            AppendObject(length, new Size(size * BoxAdvance, size * BoxAdvance), frame =>
            {
                var side = Math.Max(frame.Width - Units.FromPoints(2.3), 1);
                return new CheckBoxPrimitive(new Rect(frame.X + Units.FromPoints(0.9), frame.Y + Units.FromPoints(1), side, side), box.Checked, brush);
            }, size * BoxAscent);
        }

        /// <summary>Texto con su guía encima, centrados uno sobre otro; el renglón crece lo que la guía sobresale.</summary>
        public void AppendRuby(Ruby ruby, string text, RunFormat format)
        {
            TextLayout Set(string content, RunFormat look)
            {
                var family = look.Font is { } font ? Family(font, substitutes) : _family;
                return new TextLayout(content, Typeface(family, look.Bold, look.Italic), Units.FromPoints(Scaled(look.Size ?? style.FontSize, Scale)), Units.Brush(look.Color) ?? _foreground);
            }

            var (below, above) = (Set(text, format), Set(ruby.Text, ruby.Format));
            var width = Math.Max(below.WidthIncludingTrailingWhitespace, above.WidthIncludingTrailingWhitespace);
            var raise = Units.FromPoints(ruby.Raise);
            var ascent = Math.Max(below.Baseline, raise + above.Baseline);
            var free = width - above.WidthIncludingTrailingWhitespace;
            var letters = ruby.Alignment is RubyAlignment.Letters or RubyAlignment.Spaces && free > 0 && ruby.Text.Length > 1
                ? ruby.Text.Select(c => Set(c.ToString(), ruby.Format)).ToImmutableArray() : [above];
            var gap = letters.Length == 1 ? 0 : free / (ruby.Alignment == RubyAlignment.Letters ? letters.Length - 1 : letters.Length);
            var start = letters.Length > 1 ? ruby.Alignment == RubyAlignment.Letters ? 0 : gap / 2
                : ruby.Alignment switch { RubyAlignment.Left => 0, RubyAlignment.Right => free, _ => free / 2 };
            AppendObject(text.Length, new Size(width, ascent + below.Height - below.Baseline), frame =>
            {
                var items = ImmutableArray.CreateBuilder<Primitive>();
                void Add(TextLayout layout, double x, double baseline) => items.Add(new LabelPrimitive(
                    new Rect(x, baseline - layout.Baseline, layout.WidthIncludingTrailingWhitespace, layout.Height), layout));
                Add(below, frame.X + ((width - below.WidthIncludingTrailingWhitespace) / 2), frame.Y + ascent);
                var x = frame.X + start;
                foreach (var letter in letters)
                {
                    Add(letter, x, frame.Y + ascent - raise);
                    x += letter.WidthIncludingTrailingWhitespace + gap;
                }

                return new PicturePrimitive(items.ToImmutable(), frame);
            }, ascent);
        }
    }
}

/// <summary>El cuadro de una casilla de formulario y, si está marcada, su aspa.</summary>
internal sealed record CheckBoxPrimitive(Rect Box, bool Checked, IBrush Brush) : Primitive
{
    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

    public override void Draw(DrawingContext context)
    {
        context.DrawRectangle(new Pen(Brush, Units.FromPoints(0.72), lineJoin: PenLineJoin.Miter), Box);
        if (Checked)
        {
            var pen = new Pen(Brush, Units.FromPoints(0.48));
            context.DrawLine(pen, Box.TopLeft, Box.BottomRight);
            context.DrawLine(pen, Box.TopRight, Box.BottomLeft);
        }
    }
}
