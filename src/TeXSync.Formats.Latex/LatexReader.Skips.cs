using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// El espacio vertical entre bloques, con las reglas y las medidas de LaTeX.
internal sealed partial class LatexReader
{
    /// <summary>
    /// Lo que LaTeX ha puesto desde el último bloque. <c>\vspace</c> siempre suma; el de los entornos (<c>\addvspace</c>) solo añade
    /// lo que le falta al último para llegar a su medida, así que entre dos seguidos queda el mayor.
    /// </summary>
    private sealed class Skips
    {
        private double _last;

        public double Total { get; private set; }

        /// <summary>El de <c>\vspace*</c>, que no se pierde al principio de una página.</summary>
        public double Kept { get; private set; }

        /// <summary>Lo último fue un título: el entorno que lo sigue no añade su espacio.</summary>
        public bool AfterHeading { get; private set; }

        /// <summary>Lo que sigue no lleva <c>\parskip</c> (tras <c>\\[1cm]</c>).</summary>
        public bool SameParagraph { get; set; }

        public bool Any => Total != 0;

        public void Glue(double points, bool stays = false)
        {
            Total += points;
            Kept += stays ? points : 0;
            _last = 0; // Tras \vspace viene un \vskip 0pt, así que lo siguiente no lo cuenta.
        }

        /// <summary>Como <see cref="Glue"/>, pero el entorno que siga lo descuenta.</summary>
        public void Around(double points)
        {
            Total += points;
            _last = points;
        }

        /// <summary>Bajo un título, el primer elemento de una lista lleva el <c>\parskip</c> de fuera, no el suyo.</summary>
        public void Under(double points) => Total += points;

        public void AtLeast(double points)
        {
            if (AfterHeading)
            {
                return;
            }

            if (points < 0)
            {
                Total += points; // \addvspace resta siempre uno negativo.
            }
            else if (points > _last)
            {
                Total += points - _last;
                _last = points;
            }
        }

        public void Reset(double after = 0, bool heading = false)
        {
            (Total, _last, Kept, AfterHeading, SameParagraph) = (after, after, 0, heading, false);
        }
    }

    /// <summary>Medidas de una lista de LaTeX, en puntos.</summary>
    /// <param name="Top">Encima y debajo (<c>\topsep</c>).</param>
    /// <param name="Extra">Lo que se suma si empieza párrafo (<c>\partopsep</c>).</param>
    /// <param name="Item">Entre elementos (<c>\itemsep</c>), además del que hay entre párrafos.</param>
    /// <param name="Paragraph">Entre párrafos (<c>\parsep</c>).</param>
    private sealed record ListSkips(double Top, double Extra, double Item, double Paragraph);

    /// <summary>¿Compone <c>\maketitle</c> y el resumen como la clase article?</summary>
    private bool HasPlainTitle => _class is "article" or "extarticle" && !LatexWriter.IsLoaded(_s, "titling");

    /// <summary>El valor de una medida que las clases dan a 10, 11 y 12 puntos.</summary>
    private double BySize(double ten, double eleven, double twelve) => _fontSize <= 10 ? ten : _fontSize == 11 ? eleven : twelve;

    /// <summary>Las medidas de las clases para una lista a esa profundidad, desde 1.</summary>
    private ListSkips SkipsAt(int depth) => depth switch
    {
        <= 1 => new(BySize(8, 9, 10), BySize(2, 3, 3), BySize(4, 4.5, 5), BySize(4, 4.5, 5)),
        2 => new(BySize(4, 4.5, 5), BySize(2, 3, 3), BySize(2, 2, 2.5), BySize(2, 2, 2.5)),
        _ => new(BySize(2, 2, 2.5), BySize(1, 1, 1), BySize(2, 2, 2.5), 0),
    };

    /// <summary>Lo que separa una figura del texto de encima y del de debajo (<c>\intextsep</c>).</summary>
    private double FloatSkip => BySize(12, 12, 14);

    /// <summary>
    /// Encima de una caja alta LaTeX deja un punto (<c>\lineskip</c>) tras las letras, y Word cuenta el renglón entero: lo que hay que
    /// quitar para que una tabla o una imagen quede a la misma distancia del texto.
    /// </summary>
    private double Snug => Math.Max(0, (0.2 * NormalSize) - 1);

    private ParagraphStyle? StyleOf(Paragraph paragraph) => (_headingStyles ??= Styles().Paragraphs).GetValueOrDefault(paragraph.StyleId ?? "Normal");

    /// <summary>
    /// Pone entre un bloque y el anterior el espacio que deja LaTeX. En el modelo, como en Word, entre dos párrafos queda el mayor de
    /// los dos suyos, y una tabla no tiene: lo pone el párrafo de al lado.
    /// </summary>
    /// <param name="between">El <c>\parskip</c> que vale donde está.</param>
    /// <param name="captionOnTop">Es una leyenda encima de lo suyo: el paquete caption le deja el espacio debajo.</param>
    /// <param name="spacer">Añade un párrafo vacío de ese alto, entre dos tablas.</param>
    private Block Spaced(Block node, Skips skips, double between, bool startsPage, SourceBlock? previous, bool captionOnTop, Action<double> spacer)
    {
        var paragraph = node as Paragraph;
        var style = paragraph is null ? null : StyleOf(paragraph);
        var isHeading = paragraph?.StyleId?.StartsWith("Heading", StringComparison.Ordinal) == true || paragraph?.StyleId == Fields.ContentsHeading;
        var isCaption = paragraph?.StyleId == "Caption";
        between = isHeading ? _parSkip : between;
        var underHeading = skips.AfterHeading;
        if (isHeading)
        {
            skips.AtLeast(style!.SpaceBefore - _parSkip);
        }
        else if (isCaption && previous is not null && !captionOnTop)
        {
            skips.Glue(style!.SpaceBefore);
        }

        between = skips.SameParagraph ? 0 : between;
        var wanted = skips.Total + between;
        if (!startsPage && previous is not null)
        {
            // Entre dos párrafos de letra o interlineado distintos, LaTeX cuenta el renglón del segundo; Word, lo que baja el primero.
            var normal = Drop(ParagraphStyle.Default with { FontSize = NormalSize, FontFamily = _mainFont, LineSpacing = LineSpacingOf(_normalStretch) });
            wanted += paragraph is null || (isHeading && !underHeading) ? 0 : Drop(paragraph, style!) - normal;
            wanted -= previous.Node is not Paragraph upper || upper.StyleId?.StartsWith("Heading", StringComparison.Ordinal) == true || upper.StyleId == Fields.ContentsHeading ? 0 : Drop(upper, StyleOf(upper)!) - normal;
            wanted += _isOurs ? paragraph is null ? -normal : previous.Node is Table ? normal : 0 : 0;
        }

        var (kept, managed) = (skips.Kept, paragraph?.StyleId is null || isHeading || isCaption);
        skips.Reset(isHeading ? style!.SpaceAfter - _parSkip : managed ? 0 : Math.Max(0, style?.SpaceAfter ?? 0), isHeading);
        if (isCaption && captionOnTop)
        {
            skips.Glue(style!.SpaceBefore);
        }

        if (startsPage || previous is null)
        {
            if (startsPage && _source.HeadingCommands[0] == "chapter" && paragraph?.StyleId is "Heading1" or Fields.ContentsHeading)
            {
                // Un capítulo sí baja del borde de la página: su espacio es de los que no se pierden, y va tras un renglón vacío.
                return _isOurs ? node : paragraph! with { Format = paragraph.Format with { SpaceBefore = Math.Round((paragraph.Format.SpaceBefore ?? style!.SpaceBefore) + (_topSkip ?? NormalSize) + Drop(paragraph, style!), 1) } };
            }

            if (paragraph?.StyleId == "Title" && HasPlainTitle)
            {
                // \maketitle: un renglón vacío y dos emes; lo de center ya cabe ahí.
                return paragraph with { Format = paragraph.Format with { SpaceBefore = Math.Round((_topSkip ?? NormalSize) + (2 * NormalSize) + Drop(style!), 1) } };
            }

            // La primera línea va a \topskip del borde; tras un \vspace*, un renglón más abajo. En Word se cuenta desde lo que sube la letra.
            var top = startsPage && kept != 0 && paragraph is not null ? Math.Max(0, wanted + (_topSkip ?? NormalSize) + Drop(paragraph, style!)) : 0;
            return paragraph is not null && Math.Abs((paragraph.Format.SpaceBefore ?? style!.SpaceBefore) - top) > 0.05 && (startsPage || isHeading)
                ? paragraph with { Format = paragraph.Format with { SpaceBefore = Math.Round(top, 1) } } : node;
        }

        var over = previous.Node as Paragraph;
        var above = over is null ? 0 : over.Format.SpaceAfter ?? StyleOf(over)?.SpaceAfter ?? 0;
        if (paragraph is null)
        {
            wanted = Math.Max(0, Math.Round(wanted - (over is null || IsPicture(over) || _isOurs ? 0 : Snug), 1));
            if (over is null)
            {
                spacer(Math.Max(1, wanted));
            }
            else if (Math.Abs(above - wanted) > 0.05)
            {
                Rewrite(previous, over with { Format = over.Format with { SpaceAfter = wanted } });
            }

            return node;
        }

        wanted = Math.Max(0, Math.Round(wanted - (over is null || IsPicture(over) || !IsPicture(paragraph) ? 0 : Snug), 1));
        var own = paragraph.Format.SpaceBefore ?? style!.SpaceBefore;
        if (!managed)
        {
            wanted = Math.Max(wanted, own);
        }

        if (above > wanted + 0.05)
        {
            Rewrite(previous, over! with { Format = over.Format with { SpaceAfter = wanted } });
        }

        return Math.Abs(Math.Max(Math.Min(above, wanted), own) - wanted) > 0.05 ? paragraph with { Format = paragraph.Format with { SpaceBefore = wanted } } : node;
    }

    /// <summary>Lo que baja de la línea base el renglón de un párrafo, con lo que su interlineado añade debajo.</summary>
    private double Drop(Paragraph paragraph, ParagraphStyle style)
    {
        // En un documento escrito a mano, \vspace{18pt} junto a un \setstretch se queda en 18 pt, que es lo que se ve al editarlo.
        var spacing = _isOurs ? paragraph.Format.LineSpacing ?? style.LineSpacing : LineSpacingOf(_normalStretch);
        var run = paragraph.Inlines.OfType<TextRun>().FirstOrDefault(r => r.Text.Trim().Length > 0)?.Format ?? default;
        return Drop(style with { FontSize = run.Size ?? style.FontSize, FontFamily = run.Font ?? style.FontFamily, LineSpacing = spacing });
    }

    private static double Drop(ParagraphStyle style) => (((style.LineSpacing - 1) * Fonts.LineHeight(style.FontFamily)) + 0.22) * style.FontSize;

    /// <summary>
    /// Lo escribió <see cref="LatexWriter"/> a partir de un Word: las tablas empiezan en la línea base de lo anterior, lo siguiente se
    /// mide desde su borde y los espacios ya descuentan el interlineado.
    /// </summary>
    private bool _isOurs;

    /// <summary>¿El párrafo es una imagen sola? Su renglón mide lo que ella, sin el aire de una línea de texto.</summary>
    private static bool IsPicture(Paragraph paragraph) =>
        paragraph.Inlines.Any(i => i is Image { Floating: null }) && paragraph.Inlines.All(i => i is Image || string.IsNullOrWhiteSpace(i.PlainText));

    // ---------------------------------------------------------------- Listas

    /// <summary>Opciones que <c>\setlist</c> de enumitem da a todas las listas (vacío), a una clase o a un nivel (<c>itemize,2</c>).</summary>
    private readonly List<(string Target, string Options)> _listOptions = [];

    /// <summary>Anota <c>\setlist</c> o cambia las medidas de la lista abierta (<c>\itemsep0pt</c>, <c>\tightlist</c>); <c>false</c>, sin avanzar, si es otra cosa.</summary>
    private bool ListOrder(string name, ref int next, int end, Frame? frame)
    {
        var at = next;
        string target;
        double? points;
        switch (name)
        {
            case "setlist":
                var given = LatexLexer.Arguments(_s, ref at, end, "*om");
                _listOptions.Add((given[1] is { } kind ? _s[kind] : string.Empty, given[2] is { } options ? _s[options] : string.Empty));
                next = at;
                return true;

            case "tightlist" when frame?.Skips is { } tight:
                (frame.Skips, frame.ParSkip) = (tight with { Item = 0 }, 0);
                return true;

            case "setlength" when LatexLexer.Arguments(_s, ref at, end, "mm") is [{ } length, { } amount]:
                (target, points) = (_s[length].Trim('\\', ' '), Natural(_s[amount]));
                break;

            case "itemsep" or "parsep" or "parskip" when LatexLexer.Arguments(_s, ref at, end, "d")[0] is { } dimension:
                (target, points) = (name, Natural(_s[dimension].TrimStart('=', ' ')));
                break;

            default:
                return false;
        }

        if (frame?.Skips is not { } skips || points is not { } value || target is not ("itemsep" or "parsep" or "parskip"))
        {
            return false;
        }

        (frame.Skips, frame.ParSkip) = target == "itemsep" ? (skips with { Item = value }, frame.ParSkip) : (skips, value);
        next = at;
        return true;
    }

    /// <summary>Medidas de una lista tras aplicar las opciones de enumitem, las de <c>\setlist</c> y las suyas.</summary>
    /// <param name="level">Su nivel, desde 1.</param>
    /// <param name="label">Ancho de su número o viñeta.</param>
    /// <returns>Sus espacios, su sangría, lo que hay del número al texto y si el número empieza a la izquierda de su hueco.</returns>
    private (ListSkips Skips, double Left, double Gap, bool AtLeft) ListLook(string environment, int depth, int level, string options, double label)
    {
        var skips = environment.StartsWith("compact", StringComparison.Ordinal) ? new ListSkips(0, 0, 0, 0) : SkipsAt(depth);
        var gap = 0.5 * NormalSize;
        var (width, atLeft) = (label, false);
        var left = depth switch { 1 => 2.5, 2 => 2.2, 3 => 1.87, 4 => 1.7, _ => 1 } * NormalSize;
        if (environment == "thebibliography")
        {
            left = label + gap;
        }

        foreach (var (target, given) in _listOptions.Append((string.Empty, options)))
        {
            var parts = target.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var numbers = parts.Where(p => int.TryParse(p, out _)).ToList();
            var names = parts.Except(numbers).ToList();
            if ((names.Count > 0 && !names.Contains(environment.TrimEnd('*'))) || (numbers.Count > 0 && !numbers.Contains(level.ToString(CultureInfo.InvariantCulture))))
            {
                continue;
            }

            foreach (var (key, value) in SplitOptions(given))
            {
                var points = Natural(value);
                switch (key)
                {
                    case "nosep":
                        skips = new ListSkips(0, 0, 0, 0);
                        break;
                    case "noitemsep":
                        skips = skips with { Item = 0, Paragraph = 0 };
                        break;
                    case "topsep":
                        skips = skips with { Top = points ?? skips.Top };
                        break;
                    case "partopsep":
                        skips = skips with { Extra = points ?? skips.Extra };
                        break;
                    case "itemsep":
                        skips = skips with { Item = points ?? skips.Item };
                        break;
                    case "parsep":
                        skips = skips with { Paragraph = points ?? skips.Paragraph };
                        break;
                    case "labelsep":
                        gap = points ?? gap;
                        break;
                    case "labelwidth":
                        width = points ?? width;
                        break;
                    case "align":
                        atLeft = value.Trim() == "left";
                        break;
                    case "leftmargin":
                        left = value.Trim() is "*" or "!" ? label + gap : points ?? left;
                        break;
                }
            }
        }

        return (skips, Math.Round(left, 1), Math.Round(atLeft ? gap + width : gap, 1), atLeft);
    }
}
