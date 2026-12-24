using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Los renglones que se cortan donde los cortaba el archivo original (<see cref="LineBreaks"/>).</summary>
internal sealed partial class PageLayout
{
    /// <summary>Dónde acaba cada renglón que sigue como en el original; vacío si no se sabe o el texto ya va a otro ancho.</summary>
    private IReadOnlyList<(int End, WrittenLine Line)> BreaksOf(Paragraph paragraph, ParagraphStyle style, double width) =>
        !_placed && paragraph.Breaks is { } breaks && !_openings.ContainsKey(paragraph)
            && Math.Abs(width - Units.FromPoints(breaks.Width + style.LeftIndent + style.RightIndent)) < Units.FromPoints(1)
            ? [.. breaks.Valid(paragraph, style)]
            : [];

    /// <summary>El último renglón de una página del original puede quedarse solo en ella: el control de viudas no lo mueve.</summary>
    private static void ReleaseWritten(List<Chunk> chunks, int first)
    {
        for (var c = first; c < chunks.Count; c++)
        {
            chunks[c] = chunks[c].Room is null ? chunks[c] : chunks[c] with { KeepWithNext = false };
        }
    }

    /// <summary>El sitio que quedaba debajo de una fila, si era la última de su página en el original.</summary>
    private static double? RoomOf(List<LaidOutCell> cells) => cells.Select(c => c.Lines.Room).Max();

    internal sealed partial record Chunk
    {
        /// <summary>Es un renglón cortado como en el original.</summary>
        public bool IsAsWritten { get; init; }

        /// <summary>Los puntos que dejaba libres debajo en el original, si era el último de su página.</summary>
        public double? Room { get; init; }

        /// <summary>Lo que un renglón del original puede pasarse del margen: allí cabía, y con otra letra baja un poco más.</summary>
        public double Give => IsAsWritten ? Height * 0.25 : 0;

        /// <summary>Detrás de este renglón empieza página, como en el original, si le queda debajo el mismo sitio que allí.</summary>
        public bool EndsPage(double room) => Room is { } own && Math.Abs(room - Units.FromPoints(own)) < Height * 0.6;
    }

    private sealed partial class TextBuilder
    {
        /// <summary>Lo más que se encoge un espacio para que quepa un renglón del original: TeX llega a un tercio, y otra letra puede ser más ancha.</summary>
        private const double TightestOriginalSpace = 0.45;

        /// <summary>Dónde acaba cada renglón del original, en el texto acumulado.</summary>
        public IReadOnlyList<(int End, WrittenLine Line)> Breaks { get; init; } = [];

        /// <summary>El renglón que empieza en <paramref name="offset"/> cortado como en el original; <c>null</c> si no se sabe o no cabe.</summary>
        private (TextLine Line, int Length, Primitive? Hyphen, double? Room)? AsWritten(string text, int offset, double width, double left)
        {
            var at = 0;
            while (at < Breaks.Count && Breaks[at].End <= offset)
            {
                at++;
            }

            // Los cortes van seguidos: tras un renglón que se cortó en otro sitio, los siguientes ya no valen.
            if (at == Breaks.Count || (at == 0 ? offset != 0 : Breaks[at - 1].End != offset) || Breaks[at].End > text.Length)
            {
                return null;
            }

            var (end, original) = Breaks[at];
            TextLayout? dash = null;
            if (original.IsDivided)
            {
                var properties = PropertiesAt(end - 1);
                dash = new TextLayout("-", properties.Typeface, properties.FontRenderingEmSize, InkOf(properties));
            }

            var room = width - (dash?.WidthIncludingTrailingWhitespace ?? 0);
            var isLast = end == text.Length;
            if (Layout(text[..end], offset, room, left, ragged: true).TextLines is not [var line])
            {
                // No cabe por poco: la letra es algo más ancha, o el original encogió los espacios. Con una tabulación, como en un
                // título numerado, no se pueden encoger, pero un renglón justo puede pasarse un pelo.
                if (text.IndexOf('\t', offset, end - offset) >= 0)
                {
                    if (Layout(text[..end], offset, room * 1.01, left, ragged: true).TextLines is not [var tabbed])
                    {
                        return null;
                    }

                    line = tabbed;
                }
                else if (Loose(text[..end], offset) is not { } longer || longer.Width - room > SpacesOf(text, offset, end, longer) * TightestOriginalSpace)
                {
                    return null;
                }
                else
                {
                    longer.Justify(new SpaceJustification(room));
                    line = longer;
                }
            }
            else if (alignment == ParagraphAlignment.Justify && !isLast)
            {
                line.Justify(new SpaceJustification(room));
            }

            var x = line.Start + line.Width;
            return (line, end - offset, dash is null ? null : new LabelPrimitive(new Rect(left + x, line.Baseline - dash.Baseline, dash.WidthIncludingTrailingWhitespace, dash.Height), dash), original.Room);
        }

        /// <summary>Con qué se pinta lo que se añade a un renglón, como un guion: el texto de otro ancho deja su propio pincel transparente.</summary>
        private IBrush InkOf(TextRunProperties properties) => (properties as ScaledRunProperties)?.Ink ?? properties.ForegroundBrush ?? _foreground;

        /// <summary>El texto en un solo renglón, sin límite de ancho; <c>null</c> si lleva una tabulación, cuyo hueco depende de él.</summary>
        private TextLine? Loose(string text, int offset) =>
            text.IndexOf('\t', offset) < 0 && alignment is ParagraphAlignment.Left or ParagraphAlignment.Justify && Layout(text, offset, 100_000, 0, ragged: true).TextLines is [var line] ? line : null;

        /// <summary>Lo que miden los espacios de un renglón, sin los del final.</summary>
        private static double SpacesOf(string text, int from, int to, TextLine line)
        {
            while (to > from && text[to - 1] == ' ')
            {
                to--;
            }

            var size = 0.0;
            for (var i = from; i < to; i++)
            {
                size += text[i] == ' ' ? line.GetDistanceFromCharacterHit(new CharacterHit(i + 1 - from)) - line.GetDistanceFromCharacterHit(new CharacterHit(i - from)) : 0;
            }

            return size;
        }
    }
}
