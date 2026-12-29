using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Guarda un documento que vino de un <c>.tex</c>: copia el original y cambia solo lo editado. De un texto corregido se
/// reescriben las letras que cambiaron; de una lista con un elemento nuevo, ese elemento. Lo que no existía se escribe
/// con <see cref="LatexWriter"/>, dentro de los ámbitos (entornos, negritas...) que haya en ese punto.
/// </summary>
internal sealed partial class LatexSourceWriter
{
    private const string BeginDocument = "\\begin{document}";

    private readonly Document _document;
    private readonly LatexSource _source;
    private readonly LatexWriter _writer;
    private readonly string _s;
    private readonly string _line;
    private readonly HashSet<SourceItem> _written = new(ReferenceEqualityComparer.Instance);
    private readonly List<(int Start, int End, string Text)> _patches = [];
    /// <summary>Los <c>\maketitle</c> ya escritos, por el primero de sus textos: puede haber más de uno.</summary>
    private readonly HashSet<SourceBlock> _titles = new(ReferenceEqualityComparer.Instance);

    /// <summary>Las secciones cambiaron: las órdenes que las forman se quitan del original y se escriben de nuevo.</summary>
    private readonly bool _newSections;

    private LatexSourceWriter(Document document, LatexSource source, string figureFolder, LatexPainter? painter)
    {
        _document = document;
        _source = source;
        _s = source.Text;
        _line = source.NewLine;
        _newSections = HasSections(document, source) && !SectionsOf(document).SequenceEqual(SectionsOf(source.Original!));
        if (_newSections)
        {
            _patches.AddRange(source.SectionCommands.Select(c => (c.Start.Value, c.End.Value, string.Empty)));
        }

        _writer = new LatexWriter(document, figureFolder, painter)
        {
            Source = source,
            WritesSections = _newSections,
            SourceInlines = (inlines, style, heading, available) => Content(inlines, null, default, 0, 0, new Target(style, heading, available)),
            SourceBlock = block => block is PreservedBlock { IsUnchanged: true } && _source.Find<SourceBlock>(block) is { } own ? Slice(own.Start, own.End) : null,
        };
    }

    /// <summary>Dónde va el texto generado: su estilo, si es un título y el ancho disponible.</summary>
    private readonly record struct Target(ParagraphStyle Style, bool Heading, double Available);

    public static LatexExport Write(Document document, LatexSource source, string figureFolder, LatexPainter? painter)
    {
        if (source.IsPlaced)
        {
            return PlacedSourceWriter.Write(document, source, figureFolder, painter);
        }

        var original = source.Original!;
        return document.Blocks == original.Blocks && SectionsOf(document).SequenceEqual(SectionsOf(original))
            ? new LatexExport(source.Text, [], [])
            : new LatexSourceWriter(document, source, figureFolder, painter).Write();
    }

    /// <summary>Las secciones del documento; la última es la suya. Los encabezados pares cuentan en todas.</summary>
    private static IEnumerable<(PageSetup? Page, HeaderSet Headers, SectionStart Start, bool EvenAndOdd)> SectionsOf(Document document) =>
        document.Blocks.OfType<Paragraph>().Select(p => p.Section).OfType<Section>().Select(s => (s.Page, s.Headers, s.Start, document.EvenAndOddHeaders))
            .Append((document.Page, document.Headers, document.LastSectionStart, document.EvenAndOddHeaders));

    /// <summary>
    /// Hay secciones que escribir en el cuerpo, o las hubo. Un documento de una sola, sin órdenes en el cuerpo, tiene su
    /// página y sus encabezados en el preámbulo.
    /// </summary>
    private static bool HasSections(Document document, LatexSource source) =>
        !source.IsFragment && document.Kind != DocumentKind.Presentation && (source.SectionCommands.Exists(c => c.Start.Value >= source.Body.Start) || SectionsOf(document).Skip(1).Any()
            || document.Page?.Numbering != source.Original!.Page?.Numbering || document.Page?.Footnotes != source.Original!.Page?.Footnotes || document.Page?.Columns != source.Original!.Page?.Columns);

    /// <summary>La página sin la numeración de sus notas, que no cambia el papel ni los márgenes.</summary>
    private static PageSetup? OnlySheet(PageSetup? page) => page is null ? null : page with { Footnotes = NoteNumbering.Footnotes, Endnotes = NoteNumbering.Endnotes, VerticalAlignment = PageAlignment.Top };

    private LatexExport Write()
    {
        var first = SectionsOf(_document).First();
        var before = SectionsOf(_source.Original!).First();
        // Las páginas de las demás secciones se dan con \newgeometry, que necesita geometry desde el principio.
        var samePage = OnlySheet(first.Page) == OnlySheet(before.Page) && first.EvenAndOdd == before.EvenAndOdd && _document.Binding == _source.Original!.Binding
            && (!_newSections || LatexWriter.IsLoaded(Slice(0, _source.Body.Start), "geometry") || SectionsOf(_document).All(s => s.Page is { } page && OnlySheet(page)! with { Columns = null, Numbering = PageNumbering.Default } == OnlySheet(first.Page)! with { Columns = null, Numbering = PageNumbering.Default }));
        var sameHeaders = !_newSections && first.Headers == before.Headers && first.EvenAndOdd == before.EvenAndOdd;
        PatchTitle();
        var opening = _newSections ? New("\n" + _writer.OpenDocument()).TrimEnd() : string.Empty;
        var body = Story(_document.Blocks, _source.Body, inCell: false);
        var closing = _newSections ? New(_writer.CloseDocument()) : string.Empty;
        var tex = new StringBuilder();
        if (_source.IsFragment)
        {
            if (_writer.MissingPackages(string.Empty).Concat(_writer.OwnCommands(string.Empty, body)).ToList() is { Count: > 0 } needed)
            {
                _writer.Warn("el archivo principal necesita: " + string.Join(' ', needed));
            }
        }
        else
        {
            var begin = _source.Body.Start - BeginDocument.Length;
            var preamble = Slice(0, begin);
            if (!sameHeaders)
            {
                preamble = Section(preamble, "encabezado y pie", rest => _writer.PageStyle() + _writer.Definitions(rest));
            }

            if (!samePage)
            {
                preamble = Section(preamble, "página", rest => _document.Kind == DocumentKind.Presentation ? _writer.BeamerPage()
                    : LatexWriter.IsLoaded(rest, "geometry")
                    ? "\\geometry{" + _writer.Geometry() + "}\n"
                    : "\\usepackage[" + _writer.Geometry() + "]{geometry}\n");
            }

            foreach (var package in _writer.MissingPackages(preamble))
            {
                preamble = EndLine(preamble) + package + _line;
            }

            foreach (var own in _writer.OwnCommands(preamble, body))
            {
                preamble = EndLine(preamble) + New(own) + _line;
            }

            tex.Append(preamble).Append(BeginDocument).Append(opening);
        }

        body = SidedFigure().Replace(body, m => m.Groups["side"].Value == "{}{}"
            ? "\\begin{figure}" + m.Groups["before"].Value + m.Groups["after"].Value + "\\end{figure}"
            : "\\begin{wrapfigure}" + m.Groups["side"].Value + m.Groups["before"].Value + m.Groups["after"].Value + "\\end{wrapfigure}");
        tex.Append(LostSide().Replace(body, string.Empty));
        if (closing.Length > 0)
        {
            NewLine(tex);
            tex.Append(closing);
        }

        tex.Append(Slice(_source.Body.End, _s.Length));
        return new LatexExport(Encodable(tex.ToString()), _writer.Figures, _writer.Warnings);
    }

    /// <summary>Una figura con una marca de lado: el entorno entero cambia entre <c>figure</c> y <c>wrapfigure</c>.</summary>
    [GeneratedRegex(@"\\begin\{(?:figure\}(?:\[[^\]]*\])?|wrapfigure\}(?:\[[^\]]*\])?\{[^{}]*\}(?:\[[^\]]*\])?\{[^{}]*\})(?<before>(?:(?!\\(?:begin|end)\{(?:wrap)?figure)[^\uE002])*)\uE002(?<side>\{\w?\}\{\w*\.?\w*\})(?<after>(?:(?!\\(?:begin|end)\{(?:wrap)?figure)[^\uE002])*)\\end\{(?:wrap)?figure\}")]
    private static partial Regex SidedFigure();

    [GeneratedRegex(@"\uE002\{\w?\}\{[^}]*\}")]
    private static partial Regex LostSide();

    /// <summary>
    /// Parte del preámbulo que escribe TeXSync, entre dos comentarios, para sustituirla y no repetirla al volver a guardar.
    /// </summary>
    /// <param name="content">Lo que va en esa parte, según el resto del preámbulo.</param>
    private string Section(string preamble, string name, Func<string, string> content)
    {
        var (begin, end) = ($"% TeXSync: {name}", $"% TeXSync: fin de {name}");
        var start = preamble.IndexOf(begin + _line, StringComparison.Ordinal);
        if (start >= 0 && preamble.IndexOf(end, start, StringComparison.Ordinal) is > 0 and var stop)
        {
            var rest = preamble.Remove(start, stop + end.Length - start);
            return rest.Insert(start, begin + _line + New(content(rest)) + end);
        }

        return EndLine(preamble) + begin + _line + New(content(preamble)) + end + _line;
    }

    private string EndLine(string text) => text.Length == 0 || text[^1] == '\n' ? text : text + _line;

    /// <summary>En un archivo Latin-1 no caben otros caracteres: si hacen falta, pasa a UTF-8 y lo dice en <c>inputenc</c>.</summary>
    private string Encodable(string tex) =>
        _source.Encoding.CodePage != Encoding.Latin1.CodePage || tex.All(c => c <= '\u00FF') ? tex : InputEncoding().Replace(tex, "[utf8]{inputenc}");

    [GeneratedRegex(@"\[\w+\]\{inputenc\}")]
    private static partial Regex InputEncoding();

    /// <summary>Texto del original entre dos posiciones, con los cambios del título ya aplicados.</summary>
    private string Slice(int start, int end)
    {
        if (!_patches.Exists(p => p.Start < end && p.End > start))
        {
            return _s[start..Math.Max(start, end)];
        }

        var text = new StringBuilder();
        foreach (var (from, to, replacement) in _patches.Where(p => p.Start >= start && p.End <= end).OrderBy(p => p.Start))
        {
            text.Append(_s, start, from - start).Append(replacement);
            start = to;
        }

        return text.Append(_s, start, end - start).ToString();
    }

    /// <summary>Texto generado, con el fin de línea del archivo.</summary>
    private string New(string text) => _line == "\n" ? text : text.Replace("\n", _line, StringComparison.Ordinal);

    // ---------------------------------------------------------------- Bloques

    /// <summary>
    /// Título, autor y fecha se editan donde están definidos. Se calculan antes que el resto porque esa definición puede ir
    /// en el cuerpo, en un trozo que se copia.
    /// </summary>
    private void PatchTitle()
    {
        var remotes = _source.Body.Blocks.Where(b => b.Remote is not null).ToList();
        if (remotes.Count == 0)
        {
            return;
        }

        var present = new Dictionary<SourceBlock, List<Paragraph>>(ReferenceEqualityComparer.Instance);
        foreach (var paragraph in _document.Blocks.OfType<Paragraph>())
        {
            if (_source.Find<SourceBlock>(paragraph) is { Remote: not null } own && SameShape(paragraph, own.Node))
            {
                if (!present.TryGetValue(own, out var parts))
                {
                    present[own] = parts = [];
                }

                parts.Add(paragraph); // Partido en dos sigue siendo un solo título, de dos líneas.
            }
        }

        if (present.Count == 0)
        {
            return;
        }

        foreach (var own in remotes)
        {
            var (start, end) = (own.Remote!.Value.Start.Value, own.Remote.Value.End.Value);
            if (_patches.Exists(p => p.Start == start))
            {
                continue;
            }

            if (!present.TryGetValue(own, out var parts))
            {
                if (present.Keys.Any(p => p.Remote!.Value.Equals(own.Remote.Value)))
                {
                    continue; // Lo sigue mostrando otro \maketitle.
                }

                _patches.Add((start, end, string.Empty));
            }
            else if (parts.Count > 1 || !parts[0].IsUnchanged)
            {
                var first = LatexLexer.Blank(_s, start, end);
                var last = own.Inlines.Count > 0 ? Math.Max(own.Inlines[^1].End, first) : first;
                _patches.Add((start, end, _s[start..first] + string.Join("\\\\ ", parts.Select((p, i) => Content(p.Inlines, i == 0 ? own.Inlines : null, default, first, last, Generated(p, single: true)))) + _s[last..end]));
            }
        }
    }

    /// <summary>El primer texto del <c>\maketitle</c> que muestra este, que es el que ocupa el sitio de la orden; <c>null</c> si no lo muestra ninguno.</summary>
    private static SourceBlock? TitleCommand(SourceBlock block)
    {
        if (block.Remote is null)
        {
            return null;
        }

        while (block.Start == block.End && block.Previous is { Remote: not null } before)
        {
            block = before;
        }

        return block;
    }

    private Target Generated(Paragraph paragraph, bool single) => new(_document.Styles.Resolve(paragraph), single, _writer.TextWidth);

    private string Story(IReadOnlyList<Block> blocks, Story story, bool inCell)
    {
        var text = new StringBuilder();
        Scope? scope = null;
        SourceBlock? previous = null;
        var any = false;
        HashSet<SourceBlock>? present = null;
        List<Range> Left(SourceBlock? gone)
        {
            var left = new List<Range>();
            for (; gone is not null && !(present ??= [.. blocks.Select(b => _source.Find<SourceBlock>(b)).OfType<SourceBlock>()]).Contains(gone); gone = gone.Previous)
            {
                left.InsertRange(0, gone.Extras.Where(e => _source.SectionCommands.Contains(e) || Lasting().IsMatch(_s[e])));
            }

            return left;
        }

        // Un título o una leyenda que cambia de sitio se lleva su etiqueta; si se quedara atrás, citaría otra cosa.
        var labels = new Dictionary<SourceBlock, string>();
        for (var i = 0; i < blocks.Count; i++)
        {
            if (_source.Find<SourceBlock>(blocks[i]) is { IsGenerated: false, Remote: null, Scope: { IsSingle: true } title } titled && ReferenceEquals(titled.Story, story)
                && !labels.ContainsKey(titled))
            {
                var after = story.Blocks.Skip(titled.Index + 1).FirstOrDefault(b => !b.IsGenerated);
                var follower = blocks.Skip(i + 1).Select(b => (Block: b, Source: _source.Find<SourceBlock>(b))).FirstOrDefault(b => b.Source?.IsGenerated != true);
                if (follower.Block is null ? after is not null : follower.Source is null || !ReferenceEquals(follower.Source, after))
                {
                    labels[titled] = LabelsAfter(titled.End + title.Close.Length);
                }
            }
        }

        string? inside = null; // Campo del índice que se está pasando.
        int? ended = null;

        foreach (var each in blocks)
        {
            var block = each;
            if (ended is { } section)
            {
                if (_newSections)
                {
                    // Entre dos secciones no queda abierto ningún entorno: el que siga se vuelve a abrir.
                    Close(text, scope, null);
                    scope = null;
                    NewLine(text);
                    text.Append(_line).Append(New(_writer.NextSection(section)).TrimEnd()).Append(_line);
                }
                else
                {
                    _writer.EnterSection(section + 1);
                }
            }

            ended = ReferenceEquals(story, _source.Body) ? _writer.SectionEndingAt(block) : null;
            var own = _source.Find<SourceBlock>(block);
            if (own is null && block.Field == FieldCode.Bibliography && _source.HasBibliographyFiles)
            {
                continue; // La recompuesta con otro estilo: la escribe BibTeX, y el estilo va en \bibliographystyle.
            }

            if (own is { IsGenerated: true } && block is Paragraph { StyleId: null, Field: null, IsUnchanged: false } spacer && spacer.PlainText.Trim().Length > 0)
            {
                // Se ha escrito en el hueco que separa dos tablas: ya es un párrafo.
                (block, own) = (spacer with { Origin = null, Format = ParagraphFormat.None }, null);
            }

            if (own is { IsGenerated: true })
            {
                if (block is Paragraph { StyleId: Slides.TitleStyle, IsUnchanged: false } titled && titled.PlainText.Trim().Length > 0)
                {
                    // El título que le faltaba a la diapositiva.
                    Move(text, scope, own.Scope, item: null, [], any, inCell);
                    text.Append("\\frametitle{").Append(Content(titled.Inlines, null, default, 0, 0, Generated(titled, single: true))).Append('}');
                    (scope, previous, any) = (own.Scope, null, true);
                }

                if (block.Field == FieldCode.Bibliography && !block.IsUnchanged && _document.Works.IsEmpty)
                {
                    _writer.Warn("la bibliografía se edita en su archivo .bib: los cambios en ella no se guardan");
                }

                continue;
            }

            if (own is null && block.Field is { } field && FieldCode.Parse(field) is { IsList: true } && inside == field)
            {
                continue; // Una entrada del índice: la escribe LaTeX.
            }

            inside = block.Field;
            var known = own is not null && ReferenceEquals(own.Story, story) && SameShape(block, own.Node);
            var first = known && _written.Add(own!);
            if (block is Paragraph counted)
            {
                _writer.CountItem(counted);
            }

            if (first)
            {
                // Un bloque del archivo en su forma original: se copia con la separación que tenía, si sigue valiendo.
                var lead = TitleCommand(own!) is { } command && !_titles.Contains(command) ? command : own!;

                var gap = lead.Previous is { } prior ? Slice(prior.End, lead.Start) : Slice(story.Start, lead.Start);
                var fits = any ? lead.Previous is not null && ReferenceEquals(scope, lead.Previous.Scope) : lead.Previous is null;
                // Tras borrar o insertar, dos párrafos que separaba otra cosa necesitan su línea en blanco.
                if (fits && any && !ReferenceEquals(previous, lead.Previous) && string.IsNullOrWhiteSpace(gap) && gap.Count(c => c == '\n') < 2 && lead.Remote is null)
                {
                    fits = false;
                }

                if (fits)
                {
                    text.Append(gap);
                }
                else
                {
                    if (!any && story.Blocks.Find(b => !b.IsGenerated) is { Scope: null, ItemText: null } start)
                    {
                        text.Append(Slice(story.Start, start.Start));
                    }

                    // Lo que iba con un párrafo borrado y vale para los que siguen se queda.
                    var extras = new List<Range>(lead.Extras);
                    extras.InsertRange(0, Left(lead.Previous));

                    Move(text, scope, lead.Scope, lead.ItemText, extras, any, inCell, (lead.Previous?.End ?? story.Start)..lead.Start);
                }

                _writer.InFigure = InFigure(own!.Scope);
                Append(text, BlockContent(block, own, lead));
                _writer.InFigure = false;
                (scope, previous, any) = (own.Scope, own, true);
                if (labels.GetValueOrDefault(own) is { Length: > 0 } kept)
                {
                    Close(text, scope, own.Scope!.Outer);
                    scope = own.Scope.Outer;
                    text.Append(kept);
                }

                continue;
            }

            if (known && own!.Remote is not null)
            {
                continue; // La otra parte de un título partido: ya está en su definición.
            }

            if (known && own!.Scope is not { IsSingle: true } && block is Paragraph half)
            {
                // Un párrafo partido en dos: el segundo sigue en el mismo entorno y, en una lista, es otro elemento.
                Move(text, scope, own.Scope, own.ItemText is null ? null : NewItem(own.Scope), [], any, inCell);
                text.Append(Content(half.Inlines, null, own.Ambient, 0, 0, Generated(half, single: false)));
                (scope, previous, any) = (own.Scope, null, true);
                continue;
            }

            if (block is Paragraph item && _writer.ItemOf(item) is { } member)
            {
                var list = ListScope(scope, member, item);
                Move(text, scope, list, NewItem(list), [], any, inCell);
                text.Append(Content(item.Inlines, null, default, 0, 0, Generated(item, single: false)));
                (scope, previous, any) = (list, null, true);
                continue;
            }

            if (_document.Kind == DocumentKind.Presentation && !inCell && block is Paragraph slide && Slides.StartsSlide(slide))
            {
                scope = NewSlide(text, scope, slide, any);
                (previous, any) = (null, true);
                continue;
            }

            var generated = New(_writer.BlockText(block, inCell || InFloat(scope))).Trim();
            if (generated.Length == 0)
            {
                continue; // LaTeX no tiene párrafos vacíos.
            }

            var outer = scope;
            while (outer is { IsSingle: true } or { List: not null } or { IsFloat: true } or { Alignment: not null } or { Name: "{" or "description" or "thebibliography" })
            {
                outer = outer.Outer;
            }

            Move(text, scope, outer, item: null, [], any, inCell);
            text.Append(generated);
            (scope, previous, any) = (outer, null, true);
        }

        var last = story.Blocks.FindLast(b => !b.IsGenerated);
        if (last is null)
        {
            return any ? Slice(story.Start, story.End).TrimEnd() + (inCell ? string.Empty : _line) + text + (inCell ? string.Empty : _line) : Slice(story.Start, story.End);
        }

        foreach (var extra in any ? Left(last) : [])
        {
            NewLine(text);
            text.Append(_s[extra]).Append(_line);
        }

        if (any && ReferenceEquals(scope, last.Scope))
        {
            return text.Append(Slice(last.End, story.End)).ToString();
        }

        Close(text, scope, null);
        if (last.Scope is null)
        {
            text.Append(Slice(last.End, story.End));
        }
        else if (!inCell)
        {
            NewLine(text);
        }

        return text.ToString();
    }

    /// <summary>
    /// Empieza una diapositiva nueva. En medio de otra, la parte en dos: lo que seguía queda en la nueva, dentro del mismo
    /// ámbito. Devuelve el ámbito donde sigue el texto.
    /// </summary>
    private Scope NewSlide(StringBuilder text, Scope? scope, Paragraph first, bool any)
    {
        var content = Content(first.Inlines, null, default, 0, 0, Generated(first, single: first.StyleId == Slides.TitleStyle));
        var titled = first.StyleId == Slides.TitleStyle;
        while (scope is not null && scope.Name != "frame")
        {
            Close(text, scope, scope.Outer);
            scope = scope.Outer;
        }

        var braces = scope?.Close == "}";
        // Con \frametitle y no como argumento: así un grupo al principio de lo que sigue no se toma por el subtítulo.
        var open = (braces ? "\\frame{" : "\\begin{frame}") + _line + "\\frametitle{" + (titled ? content : string.Empty) + "}";
        if (scope is null)
        {
            scope = new Scope(null, "frame") { Open = open, Close = "\\end{frame}", IsEnvironment = true };
            Move(text, null, scope, item: null, [], any, inCell: false);
        }
        else
        {
            NewLine(text);
            text.Append(scope.Close).Append(_line).Append(_line).Append(open).Append(_line);
        }

        text.Append(titled ? string.Empty : content);
        return scope;
    }

    /// <summary>Órdenes que cambian lo que viene después, no el párrafo que tienen delante.</summary>
    [GeneratedRegex(@"^%[\uE000\uE001]|^\\(?:appendix|(?:front|main|back)matter|(?:set|addto|new)counter|(?:re)?new(?:command|environment)|providecommand|newtheorem|DeclareMathOperator|DeclareRobustCommand|def|let|pagestyle|pagenumbering|bibliographystyle|graphicspath|definecolor|selectlanguage)(?![a-zA-Z])")]
    private static partial Regex Lasting();

    private static bool InFigure(Scope? scope)
    {
        while (scope is { IsFloat: false })
        {
            scope = scope.Outer;
        }

        return scope?.Name is "figure" or "wrapfigure";
    }

    private static bool InFloat(Scope? scope)
    {
        while (scope is { IsFloat: false })
        {
            scope = scope.Outer;
        }

        return scope is not null;
    }

    private static bool SameShape(Block block, Node original) => (block, original) switch
    {
        (Paragraph a, Paragraph b) => a.StyleId == b.StyleId && a.Alignment == b.Alignment && a.Format == b.Format && a.List == b.List,
        (Table, Table) => true,
        _ => block.IsUnchanged,
    };

    private string BlockContent(Block block, SourceBlock own, SourceBlock lead)
    {
        if (own.Remote is not null)
        {
            return TitleCommand(own) is { } command && _titles.Add(command) ? _s[lead.Start..lead.End] : string.Empty;
        }

        return block switch
        {
            { IsUnchanged: true } or { Field: not null } => Slice(own.Start, own.End),
            Paragraph paragraph => Content(paragraph.Inlines, own.Inlines, own.Ambient, own.Start, own.End, Generated(paragraph, own.Scope is { IsSingle: true })),
            Table table => TableContent(table, own),
            _ => Slice(own.Start, own.End),
        };
    }

    /// <summary>El entorno de lista donde va un elemento nuevo: el abierto, si es el de su lista y nivel, o uno nuevo.</summary>
    private Scope ListScope(Scope? scope, ListItem item, Paragraph paragraph)
    {
        Scope? parent = null;
        for (var at = scope; at is not null; at = at.Outer)
        {
            if (at.List == item)
            {
                return at;
            }

            if (parent is null && at.List is { } list && list.List == item.List && list.Level < item.Level)
            {
                parent = at;
            }
        }

        if (parent is null)
        {
            parent = scope;
            while (parent is { IsSingle: true } or { List: not null } or { IsFloat: true } or { Alignment: not null } or { Name: "{" or "description" or "thebibliography" })
            {
                parent = parent.Outer;
            }
        }

        for (var level = parent?.List?.List == item.List ? parent.List!.Value.Level + 1 : 0; level <= item.Level; level++)
        {
            var (open, close) = _writer.ListEnvironment(item.List, level, paragraph);
            parent = new Scope(parent, close) { Open = open, Close = "\\end{" + close + "}", IsEnvironment = true, List = new ListItem(item.List, level) };
        }

        return parent!;
    }

    /// <summary>
    /// Pasa de un ámbito a otro: cierra y abre los que no comparten, con <c>\item</c> o la línea en blanco que separa dos
    /// párrafos.
    /// </summary>
    /// <param name="gap">Trozo del archivo donde estaban las órdenes y se abrían los ámbitos: cada orden vuelve al suyo.</param>
    private void Move(StringBuilder text, Scope? from, Scope? to, string? item, IReadOnlyList<Range> extras, bool any, bool inCell, Range gap = default)
    {
        var common = Scope.Common(from, to);
        Close(text, from, common);
        if (inCell && common is null && to is null)
        {
            text.Append(any ? "\\endgraf" + _line : string.Empty); // En una celda no siempre cabe una línea en blanco.
        }
        else if (any || !inCell)
        {
            NewLine(text);
            if (item is null && any && !EndsBlank(text))
            {
                text.Append(_line);
            }
        }

        var waiting = new Queue<Range>(extras.Where(e => !_placed.Contains(e.Start.Value) && !IsOrphan(_s[e]) && !(_newSections && _source.SectionCommands.Contains(e))));
        void Extras(int before)
        {
            while (waiting.TryPeek(out var extra) && extra.Start.Value < before)
            {
                text.Append(_s[waiting.Dequeue()]).Append(_line);
            }
        }

        Extras(gap.Start.Value);

        var opened = new Stack<Scope>();
        for (var scope = to; !ReferenceEquals(scope, common); scope = scope!.Outer)
        {
            opened.Push(scope!);
        }

        Scope? outer = null;
        var at = gap.Start.Value;
        foreach (var scope in opened)
        {
            if (waiting.Count > 0 && scope.Open.Length > 0 && _s.IndexOf(scope.Open, at, gap.End.Value - at, StringComparison.Ordinal) is >= 0 and var opening)
            {
                Extras(opening);
                at = opening + scope.Open.Length;
            }

            if (outer?.List is not null && scope.List is not null)
            {
                text.Append("\\item[] "); // Nivel intermedio sin elemento propio.
            }

            text.Append(scope.Open).Append(scope.IsEnvironment ? _line : string.Empty);
            outer = scope;
        }

        Extras(int.MaxValue);
        text.Append(item);
    }

    /// <summary>Las etiquetas que hay justo después de una posición del archivo, que ya no se repetirán en su sitio.</summary>
    private string LabelsAfter(int at)
    {
        var labels = new StringBuilder();
        while (LatexLexer.Spaces(_s, at, _source.Body.End, out _) is var start && LatexLexer.Is(_s, start, _source.Body.End, "\\label{") && LatexLexer.CloseBrace(_s, start + 6, _source.Body.End) is > 0 and var close)
        {
            at = close + 1;
            if (_placed.Add(start) && !IsOrphan(_s[start..at]))
            {
                labels.Append(_s, start, at - start);
            }
        }

        return labels.ToString();
    }

    /// <summary>Comienzo de las etiquetas ya escritas tras su título.</summary>
    private readonly HashSet<int> _placed = [];

    /// <summary>¿Es la etiqueta de algo que se borró? Si se quedara, marcaría lo que tiene delante.</summary>
    private bool IsOrphan(string extra)
    {
        if (!extra.StartsWith("\\label", StringComparison.Ordinal))
        {
            return false;
        }

        _marked ??= _document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Bookmark>().Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        _wasMarked ??= _source.Original!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Bookmark>().Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        var at = "\\label".Length;
        return LatexLexer.Arguments(extra, ref at, extra.Length, "om")[1] is { } key && extra[key].Trim() is var name && _wasMarked.Contains(name) && !_marked.Contains(name);
    }

    private HashSet<string>? _marked;
    private HashSet<string>? _wasMarked;

    /// <summary>Lo que abre un elemento nuevo en la lista que contiene a <paramref name="scope"/>.</summary>
    private static string NewItem(Scope? scope)
    {
        while (scope is { IsEnvironment: false })
        {
            scope = scope.Outer;
        }

        return scope?.ItemText ?? "\\item ";
    }

    private void Close(StringBuilder text, Scope? from, Scope? to)
    {
        for (; !ReferenceEquals(from, to); from = from!.Outer)
        {
            if (from!.IsEnvironment)
            {
                NewLine(text);
            }

            text.Append(from.Close);
        }
    }

    private void NewLine(StringBuilder text)
    {
        if (text.Length == 0 || text[^1] != '\n')
        {
            text.Append(_line);
        }
    }

    private static bool EndsBlank(StringBuilder text)
    {
        var lines = 0;
        for (var i = text.Length - 1; i >= 0 && LatexLexer.IsSpace(text[i]); i--)
        {
            lines += text[i] == '\n' ? 1 : 0;
        }

        return lines > 1;
    }

    // ---------------------------------------------------------------- Texto

    /// <summary>
    /// Contenido de un párrafo. Con <paramref name="siblings"/> (los elementos del párrafo original) se copian también las
    /// separaciones entre ellos, donde están las órdenes de formato y los comentarios.
    /// </summary>
    private string Content(IReadOnlyList<Inline> inlines, List<SourceInline>? siblings, RunFormat ambient, int start, int end, Target target)
    {
        var text = new StringBuilder();
        Scope? scope = null;
        var any = false;
        var used = new HashSet<SourceInline>(ReferenceEqualityComparer.Instance);
        foreach (var inline in inlines)
        {
            var own = _source.Find<SourceInline>(inline);
            var known = own is not null && own.Ambient == ambient && Equals(inline.Wrapper, own.Node.Wrapper) && (inline is not TextRun run || run.Format == ((TextRun)own.Node).Format);
            if (known)
            {
                var place = siblings is not null && ReferenceEquals(own!.Siblings, siblings) && used.Add(own);
                if (place && (any ? own!.Index > 0 && ReferenceEquals(scope, siblings![own.Index - 1].Scope) : own!.Index == 0))
                {
                    // Como estaba: la unión con lo anterior ya era la del archivo.
                    Append(text, Slice(own.Index == 0 ? start : siblings![own.Index - 1].End, own.Start));
                    Append(text, InlineContent(inline, own, target));
                }
                else
                {
                    MoveInline(text, scope, own!.Scope);
                    Join(text, InlineContent(inline, own, target));
                }

                (scope, any) = (own.Scope, true);
                continue;
            }

            // Formato nuevo: se queda en el ámbito más interior que no le pone nada de más y añade lo que le falta.
            var wanted = inline is TextRun { Format: var format } ? format : (scope?.Format ?? ambient);
            var next = scope;
            while (next is not null && !(Equals(WrapperOf(next), inline.Wrapper) && IsWithin(next.Format, wanted)))
            {
                next = next.Outer;
            }

            if (next is null && inline.Wrapper is { } wrapper)
            {
                next = _source.Find<Scope>(wrapper);
            }

            MoveInline(text, scope, next);
            (scope, any) = (next, true);
            Join(text, New(Styled(inline, next?.Format ?? ambient, own, target)));
        }

        if (siblings is { Count: > 0 } && any && ReferenceEquals(scope, siblings[^1].Scope))
        {
            Append(text, Slice(siblings[^1].End, end));
        }
        else
        {
            MoveInline(text, scope, null);
        }

        return text.ToString();
    }

    private static Wrapper? WrapperOf(Scope? scope)
    {
        while (scope is { Wrapper: null })
        {
            scope = scope.Outer;
        }

        return scope?.Wrapper;
    }

    private static void MoveInline(StringBuilder text, Scope? from, Scope? to)
    {
        var common = Scope.Common(from, to);
        for (; !ReferenceEquals(from, common); from = from!.Outer)
        {
            text.Append(from!.Close);
        }

        var opened = new Stack<Scope>();
        for (; !ReferenceEquals(to, common); to = to!.Outer)
        {
            opened.Push(to!);
        }

        foreach (var scope in opened)
        {
            Append(text, scope.Open);
        }
    }

    /// <summary>Añade texto sin que una orden que quedó al final se lleve sus primeras letras (<c>\LaTeX</c> + <c>es</c>).</summary>
    private static void Append(StringBuilder text, string next)
    {
        if (next.Length > 0 && char.IsAsciiLetter(next[0]) && EndsInCommand(text, text.Length))
        {
            text.Append("{}");
        }

        text.Append(next);
    }

    /// <summary>
    /// Como <see cref="Append"/>, para dos textos que no estaban juntos en el archivo: TeX se come los espacios que siguen a
    /// una orden (<c>\bfseries</c> + <c> y</c>), y aquí el espacio sí cuenta.
    /// </summary>
    private static void Join(StringBuilder text, string next)
    {
        if (next.Length > 0 && LatexLexer.IsSpace(next[0]))
        {
            var end = text.Length;
            while (end > 0 && LatexLexer.IsSpace(text[end - 1]))
            {
                end--;
            }

            if (EndsInCommand(text, end))
            {
                text.Append("{}");
            }
        }

        Append(text, next);
    }

    /// <summary>¿Acaba en <c>\letras</c> lo que hay antes de <paramref name="end"/>?</summary>
    private static bool EndsInCommand(StringBuilder text, int end)
    {
        var i = end - 1;
        while (i >= 0 && char.IsAsciiLetter(text[i]))
        {
            i--;
        }

        if (i < 0 || i == end - 1 || text[i] != '\\')
        {
            return false;
        }

        var slashes = 0; // «\\nombre» es un salto de línea y texto, no una orden.
        for (; i >= 0 && text[i] == '\\'; i--)
        {
            slashes++;
        }

        return slashes % 2 == 1;
    }

    /// <summary>Un elemento nuevo o con otro formato, escrito con las órdenes que le faltan al ámbito donde va.</summary>
    private string Styled(Inline inline, RunFormat outside, SourceInline? own, Target target)
    {
        if (own is not null && own.Start == own.End)
        {
            return string.Empty;
        }

        if (inline is not TextRun run)
        {
            return own is not null && (inline.IsUnchanged || inline is PreservedInline || SameNote(inline, own.Node)) ? Slice(own.Start, own.End) : _writer.InlineText(inline, target.Style, target.Heading, target.Available);
        }

        var format = run.Format;
        var reset = !IsWithin(outside, format);
        var missing = reset ? format : new RunFormat(
            format.Bold && !outside.Bold,
            format.Italic && !outside.Italic,
            format.Underline && !outside.Underline,
            format.Font == outside.Font ? null : format.Font,
            format.Size == outside.Size ? null : format.Size,
            format.Color == outside.Color ? null : format.Color,
            format.Strike && !outside.Strike,
            format.Highlight == outside.Highlight ? null : format.Highlight,
            format.Script == outside.Script ? ScriptPosition.Normal : format.Script,
            format.SmallCaps && !outside.SmallCaps,
            format.UnderlineKind,
            format.DoubleStrike && !outside.DoubleStrike,
            format.AllCaps && !outside.AllCaps);
        var text = own is not null && run.Field is not null
            ? _writer.Styled(Slice(own.Start, own.End), missing, target.Style.FontSize)
            : _writer.InlineText(run with { Format = missing }, target.Style, target.Heading, target.Available);
        return reset ? "{\\normalfont" + (outside.Size is not null ? "\\normalsize" : string.Empty) + (outside.Color is not null ? "\\normalcolor" : string.Empty) + " " + text + "}" : text;
    }

    /// <summary>¿Se llega a <paramref name="wanted"/> solo añadiendo formato a <paramref name="outside"/>?</summary>
    private static bool IsWithin(RunFormat outside, RunFormat wanted) =>
        (!outside.Bold || wanted.Bold) && (!outside.Italic || wanted.Italic) && (!outside.Underline || wanted.Underline)
        && (outside.Font is null || wanted.Font is not null) && (outside.Size is null || wanted.Size is not null) && (outside.Color is null || wanted.Color is not null)
        && (!outside.Strike || wanted.Strike) && (outside.Highlight is null || wanted.Highlight is not null)
        && (outside.Script == ScriptPosition.Normal || wanted.Script == outside.Script) && (!outside.SmallCaps || wanted.SmallCaps)
        && (!outside.Underline || wanted.UnderlineKind == outside.UnderlineKind) && (!outside.DoubleStrike || wanted.DoubleStrike) && (!outside.AllCaps || wanted.AllCaps);

    /// <summary>¿Es la misma nota, aunque los números de sus referencias sean ya otros?</summary>
    private static bool SameNote(Inline inline, Node original) =>
        inline is Note a && original is Note b && a.Mark == b.Mark && a.AtEnd == b.AtEnd && a.Blocks.Length == b.Blocks.Length
        && a.Blocks.Zip(b.Blocks).All(pair => pair is (Paragraph p, Paragraph q) && p.Inlines.Length == q.Inlines.Length
            && p.Inlines.Zip(q.Inlines).All(i => i.First.IsUnchanged || i.First.Field is not null || (i.First is PreservedInline x && i.Second is PreservedInline y && x.Kind == y.Kind)));

    private string InlineContent(Inline inline, SourceInline own, Target target)
    {
        // Un campo muestra un valor calculado: en el archivo solo está la orden.
        if (inline.IsUnchanged || inline.Field is not null || inline is PreservedInline || own.Start == own.End || SameNote(inline, own.Node))
        {
            return Slice(own.Start, own.End);
        }

        switch (inline)
        {
            case Image { Floating: null } image when _writer.InFigure && own.Node is Image { Floating: not null }:
                return LatexWriter.FigureSide + "{}{}" + New(_writer.InlineText(image, target.Style, target.Heading, target.Available));
            case TextRun run when own.Node is TextRun original:
                return Patch(original.Text, run.Text, own.Start, own.End, target);
            case Equation equation when own.Formula is { } formula && equation.Display == ((Equation)own.Node).Display:
                _writer.UseMath(equation.Latex);
                return _s[own.Start..formula.Start.Value] + New(Formula(equation.Latex, own)) + _s[formula.End.Value..own.End];
            case Image image when own.Node is Image { Floating: null } before && before.ResourceId == image.ResourceId && image.Floating is null && _source.Images.ContainsKey(image.ResourceId):
                return Picture(_s[own.Start..own.End], before, image, New(_writer.InlineText(image, target.Style, target.Heading, target.Available)));
            default:
                return New(_writer.InlineText(inline, target.Style, target.Heading, target.Available));
        }
    }

    /// <summary>
    /// Cambia en el original solo las letras que difieren entre los dos textos: los saltos de línea, acentos y ligaduras
    /// de lo demás quedan como estaban escritos.
    /// </summary>
    private string Patch(string before, string after, int start, int end, Target target)
    {
        // starts[i]: posición en el archivo del carácter i, o −1 si está en medio de algo indivisible (\ldots, \TeX).
        var starts = new List<int>(before.Length + 1);
        for (var at = start; at < end && LatexLexer.TextAtom(_s, at, end, out var next, out var atom); at = next)
        {
            for (var i = 0; i < atom.Length; i++)
            {
                starts.Add(i == 0 ? at : -1);
            }
        }

        if (starts.Count != before.Length)
        {
            return New(_writer.InlineText(new TextRun(after), target.Style, target.Heading, target.Available));
        }

        starts.Add(end);
        var limit = Math.Min(before.Length, after.Length);
        var prefix = 0;
        while (prefix < limit && before[prefix] == after[prefix])
        {
            prefix++;
        }

        while (starts[prefix] < 0)
        {
            prefix--;
        }

        var suffix = 0;
        while (suffix < limit - prefix && before[^(suffix + 1)] == after[^(suffix + 1)])
        {
            suffix++;
        }

        while (starts[before.Length - suffix] < 0)
        {
            suffix--;
        }

        var text = new StringBuilder(_s, start, starts[prefix] - start, end - start + 16);
        Join(text, New(_writer.PlainText(after[prefix..^suffix], target.Heading)));
        Join(text, _s[starts[before.Length - suffix]..end]);
        return text.ToString();
    }

    /// <summary>
    /// La fórmula editada, sin el <c>aligned</c> que el entorno del archivo ya da y con las etiquetas (<c>\label</c>,
    /// <c>\nonumber</c>) de cada renglón de la original.
    /// </summary>
    private string Formula(string latex, SourceInline own)
    {
        if (own.FormulaWrapper is { } wrapper)
        {
            var open = wrapper == "array" ? "\\begin{array}{rcl}" : "\\begin{" + wrapper + "}";
            var close = "\\end{" + wrapper + "}";
            if (latex.StartsWith(open, StringComparison.Ordinal) && latex.EndsWith(close, StringComparison.Ordinal))
            {
                latex = latex[open.Length..^close.Length];
            }
        }

        var tags = Equation.RowsOf(_s[own.Formula!.Value]).ConvertAll(row => string.Concat(FormulaTag().Matches(row).Select(m => m.Value)));
        if (tags.TrueForAll(t => t.Length == 0))
        {
            return latex;
        }

        var rows = Equation.RowsOf(latex);
        for (var i = 0; i < tags.Count; i++)
        {
            rows[Math.Min(i, rows.Count - 1)] += tags[i];
        }

        return string.Join("\\\\", rows);
    }

    [GeneratedRegex(@"\\(?:label|tag\*?)\s*\{[^{}]*\}|\\(?:nonumber|notag)(?![a-zA-Z])")]
    private static partial Regex FormulaTag();

    /// <summary>
    /// Una imagen con otro tamaño, recorte o marco: toma de <paramref name="written"/>, como la escribiría TeXSync, solo lo que cambió.
    /// Las demás opciones (el giro, la página) y la ruta quedan como estaban.
    /// </summary>
    private static string Picture(string original, Image before, Image image, string written)
    {
        const string Order = "\\includegraphics";
        var (old, now) = (Parts(original), Parts(written));
        if (old is null || now is null)
        {
            return written;
        }

        string[] changed =
        [
            .. before.Crop != image.Crop ? ["trim", "clip", "viewport"] : Array.Empty<string>(),
            // Al recortar cambia la proporción: con una sola medida, LaTeX pondría otra altura.
            .. before.Crop != image.Crop || before.Width != image.Width || before.Height != image.Height ? ["width", "height", "totalheight", "scale", "keepaspectratio"] : Array.Empty<string>(),
        ];
        var options = now.Value.Options.Where(o => changed.Contains(o.Key)).Concat(old.Value.Options.Where(o => !changed.Contains(o.Key)))
            .Select(o => o.Value.Length == 0 ? o.Key : o.Key + "=" + (o.Value.Contains(',', StringComparison.Ordinal) ? "{" + o.Value + "}" : o.Value)).ToList();

        // El marco va por fuera: si no cambió, queda el que estaba escrito.
        var frame = PictureFrame.Of(before) == PictureFrame.Of(image) ? old.Value : now.Value;
        return frame.Open + Order + (old.Value.Star ? "*" : string.Empty) + (options.Count == 0 ? string.Empty : "[" + string.Join(',', options) + "]") + "{" + old.Value.Path + "}" + frame.Close;

        static (string Open, bool Star, List<(string Key, string Value)> Options, string Path, string Close)? Parts(string text)
        {
            var at = text.IndexOf(Order, StringComparison.Ordinal);
            if (at < 0)
            {
                return null;
            }

            var next = at + Order.Length;
            var arguments = LatexLexer.Arguments(text, ref next, text.Length, "*om");
            return (text[..at], arguments[0] is not null, LatexReader.SplitOptions(arguments[1] is { } range ? text[range] : string.Empty), arguments[2] is { } path ? text[path] : string.Empty, text[next..]);
        }
    }

    // ---------------------------------------------------------------- Tablas

    /// <summary>
    /// Tabla editada: cambia el contenido de sus celdas y añade o quita filas sobre el original. Si cambian sus columnas,
    /// combinaciones o bordes, se escribe de nuevo.
    /// </summary>
    private string TableContent(Table table, SourceBlock own)
    {
        var original = (Table)own.Node;
        var source = own.Table!;
        var columns = original.Grid.Length;
        var patched = !table.Rows.IsEmpty && table.StyleId == original.StyleId && table.Grid.SequenceEqual(original.Grid) && table.Borders == original.Borders && table.Alignment == original.Alignment
            && (!original.Rows.Any(r => r.RepeatHeader) && !table.Rows.Any(r => r.RepeatHeader) || original.Rows.Count(r => r.RepeatHeader) == table.Rows.TakeWhile(r => r.RepeatHeader).Count())
            && table.Rows.All(row => _source.Find<SourceRow>(row) is { } known && source.Rows.IndexOf(known) is >= 0 and var i ? SameCells(row, original.Rows[i], known) : IsPlain(row, columns));
        if (!patched)
        {
            return New(_writer.BlockText(table, inTable: InFloat(own.Scope) || (!_s.AsSpan(own.Start).StartsWith("\\begin{longtable}") && !table.Rows[0].RepeatHeader))).Trim();
        }

        var text = new StringBuilder(Slice(own.Start, source.Start));
        var used = new HashSet<SourceRow>(ReferenceEqualityComparer.Instance);
        var ruled = original.Borders.InsideHorizontal is not null;
        var terminated = true;
        SourceRow? last = null;
        for (var r = 0; r < table.Rows.Length; r++)
        {
            var row = table.Rows[r];
            if (!terminated)
            {
                text.Append(" \\\\");
            }

            if (_source.Find<SourceRow>(row) is { } known && used.Add(known))
            {
                // Si una fila nueva va antes de la primera, se queda con sus líneas de arriba.
                var from = r > 0 && ReferenceEquals(known, source.Rows[0]) ? known.Content : known.Start;
                if (from == known.Content && from != known.Start)
                {
                    text.Append(_line).Append(ruled ? "\\hline" + _line : string.Empty);
                }

                for (var c = 0; c < known.Cells.Count && c < row.Cells.Length; c++)
                {
                    var story = known.Cells[c];
                    if (!row.Cells[c].IsUnchanged)
                    {
                        text.Append(Slice(from, story.Start)).Append(Story(row.Cells[c].Blocks, story, inCell: true));
                        from = story.End;
                    }
                }

                text.Append(Slice(from, known.End));
                (terminated, last) = (known.IsTerminated, known);
                continue;
            }

            if (r == 0)
            {
                text.Append(Slice(source.Rows[0].Start, source.Rows[0].Content));
            }
            else
            {
                text.Append(_line).Append(ruled ? "\\hline" + _line : string.Empty);
            }

            text.Append(string.Join(" & ", row.Cells.Select(cell => string.Join("\\endgraf ", cell.Blocks.OfType<Paragraph>()
                .Select(p => Content(p.Inlines, null, own.Ambient, 0, 0, Generated(p, single: false)))))));
            text.Append(" \\\\");
            (terminated, last) = (true, null);
        }

        // La última fila del archivo puede no llevar «\\»: si ya no es la última, la que lo es lo necesita o no según el caso.
        if (!terminated && !ReferenceEquals(last, source.Rows[^1]))
        {
            text.Append(" \\\\");
        }

        return text.Append(Slice(source.Rows[^1].End, own.End)).ToString();
    }

    private static bool SameCells(TableRow row, TableRow original, SourceRow source) =>
        row.Cells.Length == original.Cells.Length && row.Cells.Zip(original.Cells).Select((pair, i) => (pair.First, pair.Second, Written: i < source.Cells.Count)).All(c =>
            c.First.GridSpan == c.Second.GridSpan && c.First.Merge == c.Second.Merge && c.First.Borders == c.Second.Borders && c.First.Shading == c.Second.Shading
            && c.First.VerticalAlignment == c.Second.VerticalAlignment && (c.Written || c.First.PlainText.Length == 0));

    private static bool IsPlain(TableRow row, int columns) =>
        row.Cells.Length == columns && row.Cells.All(c => c is { GridSpan: 1, Merge: VerticalMerge.None, Shading: null } && c.Blocks.All(b => b is Paragraph));
}
