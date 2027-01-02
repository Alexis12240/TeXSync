using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Cómo entra una tabla pegada dentro de otra: las opciones de pegado de tabla de Word.</summary>
public enum TablePaste
{
    /// <summary>Pone su contenido en las celdas desde la del cursor (Sobrescribir celdas).</summary>
    Overwrite,

    /// <summary>Entra entera dentro de la celda del cursor (Anidar tabla).</summary>
    Nest,

    /// <summary>Sus filas se insertan encima de la del cursor (Insertar como filas nuevas).</summary>
    InsertRows,
}

/// <summary>Copiar y pegar con formato: trozos de documento (<see cref="Clipping"/>) que van y vienen del portapapeles.</summary>
public static partial class Editing
{
    /// <summary>
    /// Copia lo que hay entre dos posiciones del mismo contenedor, con su formato: el primer y el último párrafo
    /// recortados, los bloques de en medio enteros (tablas incluidas). Los saltos de sección no se copian.
    /// </summary>
    public static Clipping Copy(this Document document, TextPosition from, TextPosition to)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        var blocks = ImmutableArray.CreateBuilder<Block>();
        if (from.Paragraph.SameContainer(to.Paragraph))
        {
            var container = document.ContainerOf(from.Paragraph);
            for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
            {
                if (container[i] is Paragraph paragraph)
                {
                    var start = i == from.Paragraph.Index ? from.Offset : 0;
                    var end = i == to.Paragraph.Index ? to.Offset : int.MaxValue;
                    blocks.Add(DeleteRange(DeleteRange(paragraph, end, int.MaxValue), 0, start) with { Section = null });
                }
                else
                {
                    blocks.Add(container[i]);
                }
            }
        }

        return new Clipping(blocks.ToImmutable()) { Styles = document.Styles, Resources = document.Resources, Source = document.SourceAt(from.Paragraph) };
    }

    /// <summary>
    /// De qué instantánea son los orígenes de un sitio del documento: la suya o, en un cuadro de texto que la tiene propia, la
    /// del cuadro; <c>null</c> si allí no valen los de ninguna.
    /// </summary>
    public static object? SourceAt(this Document document, BlockPath path) =>
        document.ShapeAround(path) is { Source: IOwnText own } shape ? shape.Blocks.All(b => b.Origin is null) ? null : own : document.Source;

    /// <summary>
    /// Copia un bloque de celdas: una tabla con solo esas filas y columnas, con su formato. Se pega sobre las
    /// celdas de otra tabla (<see cref="Paste"/>) o, fuera de una tabla, como tabla nueva.
    /// </summary>
    public static Clipping CopyCells(this Document document, CellRange range)
    {
        var table = (Table)document.BlockAt(range.Table);
        var grid = Grid(table);
        var width = range.LastColumn - range.FirstColumn + 1;
        var rows = table.Rows.Skip(range.FirstRow).Take(range.LastRow - range.FirstRow + 1).Select(row =>
        {
            var cells = CellsIn(row, range).ToImmutableArray();
            return row with { Cells = cells.IsEmpty ? [new TableCell([new Paragraph(null, [])], width)] : cells };
        });
        var copy = table with
        {
            Grid = [.. grid.Skip(range.FirstColumn).Take(width)],
            Rows = [.. rows],
            Indent = default,
        };
        return new Clipping([copy]) { Styles = document.Styles, Resources = document.Resources, Source = document.SourceAt(range.Table) };
    }

    /// <summary>
    /// Pega un trozo en una posición. Un solo párrafo entra en el del cursor y toma su formato de párrafo; varios
    /// lo parten: el primero se une a la parte izquierda (o conserva su formato si estaba vacía) y el último a la
    /// derecha (o conserva el suyo si se pega al final del párrafo). Una tabla sola pegada dentro de una tabla (un
    /// bloque de celdas copiado) entra según <paramref name="table"/>: por defecto sobrescribe las celdas desde la del
    /// cursor, como «Sobrescribir celdas» de Word.
    /// Los estilos, listas e imágenes que el documento no tiene se traen del trozo. Devuelve el cursor al final de
    /// lo pegado.
    /// </summary>
    public static (Document Document, TextPosition Caret) Paste(this Document document, TextPosition at, Clipping clipping, TablePaste table = TablePaste.Overwrite)
    {
        var (adopted, blocks) = Adopt(document, clipping, document.SourceAt(at.Paragraph));
        if (blocks.IsEmpty)
        {
            return (document, at);
        }

        document = adopted;
        if (table != TablePaste.Nest && blocks is [Table cells] && document.CellAt(at.Paragraph) is var (tablePath, row, cell))
        {
            var into = (Table)document.BlockAt(tablePath);
            if (table == TablePaste.Overwrite)
            {
                return document.OverwriteCells(tablePath, row, StartColumn(into.Rows[row], cell), cells);
            }

            // Filas vacías como la del cursor encima de ella (dentro de una combinación vertical, la continúan), que se
            // llenan desde la primera columna.
            var template = into.Rows[row];
            var blank = template with
            {
                Origin = null,
                Cells = [.. template.Cells.Select(c => Blank(c) with { Origin = null, Merge = c.Merge == VerticalMerge.Continue ? VerticalMerge.Continue : VerticalMerge.None })],
            };
            document = document.ReplaceAt(tablePath, into with { Rows = into.Rows.InsertRange(row, Enumerable.Repeat(blank, cells.Rows.Length)) });
            return document.OverwriteCells(tablePath, row, 0, cells);
        }

        var path = at.Paragraph;
        var target = document.ParagraphAt(path);
        var (left, right) = Split(target, at.Offset);
        if (blocks is [Paragraph only])
        {
            var joined = Tidy(target with { Inlines = [.. left.Inlines, .. only.Inlines, .. right.Inlines] });
            return (document.ReplaceAt(path, joined), at with { Offset = at.Offset + only.PlainText.Length });
        }

        var pasted = new List<Block>();
        if (blocks[0] is Paragraph first)
        {
            // Al principio de un párrafo, el primero pegado conserva su estilo, como en Word.
            var empty = left.Inlines.All(i => i is TextRun { Text.Length: 0 });
            pasted.Add(Tidy((empty ? first : left) with { Inlines = [.. left.Inlines, .. first.Inlines] }));
        }
        else
        {
            pasted.Add(left);
            pasted.Add(blocks[0]);
        }

        for (var i = 1; i < blocks.Length - 1; i++)
        {
            pasted.Add(blocks[i]);
        }

        var offset = 0;
        if (blocks.Length > 1 && blocks[^1] is Paragraph last)
        {
            // Se une a la parte derecha y toma su formato de párrafo; al final de un párrafo, conserva el suyo.
            var end = right.Inlines.All(i => i is TextRun { Text.Length: 0 });
            pasted.Add(Tidy((end ? last with { Section = right.Section } : right) with { Inlines = [.. last.Inlines, .. right.Inlines] }));
            offset = last.PlainText.Length;
        }
        else
        {
            if (blocks.Length > 1)
            {
                pasted.Add(blocks[^1]);
            }

            pasted.Add(right);
        }

        document = document.UpdateContainer(path, container => container.RemoveAt(path.Index).InsertRange(path.Index, pasted));
        return (document, new TextPosition(path.WithIndex(path.Index + pasted.Count - 1), offset));
    }

    /// <summary>
    /// Pasa todo el contenido de un documento de otro formato a uno en blanco de este: cuerpo, encabezados y pies, con las
    /// reglas de <see cref="Paste"/> (los estilos que ya existen aquí toman su aspecto de aquí; lo que solo entiende el
    /// otro formato se queda en su texto). El papel y los márgenes son los del documento en blanco; la numeración, las columnas
    /// y el comienzo de la última sección, los del contenido.
    /// </summary>
    public static Document Receive(this Document blank, Document content)
    {
        content = Fields.WithContentsMarks(content);
        Clipping From(ImmutableArray<Block> blocks) => new(blocks) { Styles = content.Styles, Resources = content.Resources, Source = content.Source };

        var (document, body) = Adopt(blank, From(content.Blocks), blank.Source, whole: true);
        var headers = HeaderSet.Empty with { TitlePage = content.Headers.TitlePage };
        foreach (var slot in Enum.GetValues<HeaderSlot>())
        {
            if (content.Headers[slot] is { } story)
            {
                (document, var blocks) = Adopt(document, From(story.Blocks), document.Source, whole: true);
                headers = headers.With(slot, new HeaderFooter(blocks));
            }
        }

        return document with
        {
            Blocks = body is [.., Paragraph] ? body : body.Add(new Paragraph(null, [])), // Tras una tabla final hace falta un párrafo.
            Page = content.Page is { } page && document.Page is { } paper
                ? paper with { Columns = page.Columns, LineNumbers = page.LineNumbers, Numbering = page.Numbering, Footnotes = page.Footnotes, Endnotes = page.Endnotes }
                : document.Page,
            LastSectionStart = content.LastSectionStart,
            Headers = headers,
            EvenAndOddHeaders = content.EvenAndOddHeaders,
            Binding = content.Binding,
            Hyphenation = content.Hyphenation,
        };
    }

    /// <summary>
    /// Pone el contenido de las celdas de <paramref name="cells"/> en las de la tabla desde la fila
    /// <paramref name="row"/> y la columna <paramref name="column"/> de su rejilla, con su sombreado y su alineación;
    /// la tabla conserva su estructura y sus bordes. Si faltan filas se añaden al final; lo que pasa del borde derecho
    /// no se pega. El cursor queda al final de la última celda pegada.
    /// </summary>
    private static (Document Document, TextPosition Caret) OverwriteCells(this Document document, BlockPath tablePath, int row, int column, Table cells)
    {
        var table = (Table)document.BlockAt(tablePath);
        while (table.Rows.Length < row + cells.Rows.Length)
        {
            var template = table.Rows[^1];
            var blank = template with { Origin = null, Cells = [.. template.Cells.Select(c => Blank(c) with { Origin = null, Merge = VerticalMerge.None })] };
            table = table with { Rows = table.Rows.Add(blank) };
        }

        TextPosition? caret = null;
        for (var i = 0; i < cells.Rows.Length; i++)
        {
            var target = table.Rows[row + i];
            var written = new HashSet<int>();
            var start = 0;
            foreach (var source in cells.Rows[i].Cells)
            {
                var at = CellIndexAt(target, column + start);
                start += Span(source);
                if (source.Merge == VerticalMerge.Continue || at < 0 || target.Cells[at].Merge == VerticalMerge.Continue)
                {
                    continue;
                }

                // Una celda ancha que recibe varias se queda con el contenido de todas.
                var old = target.Cells[at];
                var content = written.Add(at) ? source.Blocks : old.Blocks.AddRange(source.Blocks);
                target = target.ReplaceCell(at, old with { Blocks = content, Shading = source.Shading, VerticalAlignment = source.VerticalAlignment });
                var last = content.Length - 1;
                while (last > 0 && content[last] is not Paragraph)
                {
                    last--;
                }

                caret = new TextPosition(new BlockPath([.. tablePath.Steps, row + i, at, last]), content[last].PlainText.Length);
            }

            table = table.ReplaceRow(row + i, target);
        }

        return (document.ReplaceAt(tablePath, table), caret ?? CaretIn(tablePath, table, row, column));
    }

    /// <summary>Quita los fragmentos vacíos que dejó partir el párrafo, salvo si es lo único que tiene.</summary>
    private static Paragraph Tidy(Paragraph paragraph) =>
        paragraph.Inlines.Any(i => i is not TextRun { Text.Length: 0 })
            ? paragraph with { Inlines = [.. paragraph.Inlines.Where(i => i is not TextRun { Text.Length: 0 })] }
            : paragraph.Inlines.Length > 1 ? paragraph with { Inlines = [paragraph.Inlines[0]] } : paragraph;

    /// <summary>
    /// Prepara los bloques de un trozo para un documento: trae las listas e imágenes que le faltan y, si un estilo
    /// no existe en él, pasa su formato al párrafo y al texto (como «Mantener formato de origen» de Word). Los orígenes
    /// solo se conservan si el trozo viene del mismo archivo, y solo en párrafos, texto, tablas y ecuaciones. Lo que
    /// el modelo aún no edita (marcadores, comentarios, cambios controlados) lleva identificadores únicos o bytes de
    /// otro archivo: en la copia se queda en su texto. Las formas y cuadros de texto se copian como formas nuevas,
    /// con su texto sin orígenes: el formato las escribe de nuevo a partir de su elemento original.
    /// </summary>
    /// <param name="source">La instantánea de los orígenes del sitio donde se pega (<see cref="SourceAt"/>).</param>
    /// <param name="whole">
    /// Es un documento completo: se quedan sus marcadores y los bloques generados (índice, bibliografía). En un trozo
    /// pegado los marcadores repetirían nombre.
    /// </param>
    private static (Document Document, ImmutableArray<Block> Blocks) Adopt(Document document, Clipping clipping, object? source, bool whole = false)
    {
        var same = clipping.Source is not null && ReferenceEquals(clipping.Source, source);
        var keep = same;
        var styles = document.Styles;
        var resources = document.Resources;
        var lists = new Dictionary<int, int>();
        var sequences = new Dictionary<int, int>();
        var images = new Dictionary<string, string>();
        var comments = clipping.WithComments ? NewCommentIds(document, clipping) : [];

        int List(int id)
        {
            if (lists.TryGetValue(id, out var mapped))
            {
                return mapped;
            }

            if (clipping.Styles.Lists.GetValueOrDefault(id) is not { } definition
                || ReferenceEquals(styles.Lists.GetValueOrDefault(id), definition))
            {
                return lists[id] = id;
            }

            var created = styles.Lists.IsEmpty ? 1 : Math.Max(styles.Lists.Keys.Max(), 0) + 1;
            if (!sequences.TryGetValue(definition.Sequence, out var sequence))
            {
                sequences[definition.Sequence] = sequence = -created;
            }

            styles = styles with { Lists = styles.Lists.SetItem(created, definition with { Sequence = sequence }) };
            return lists[id] = created;
        }

        string Picture(string id)
        {
            if (images.TryGetValue(id, out var mapped))
            {
                return mapped;
            }

            if (clipping.Resources.Find(id) is not { } resource || ReferenceEquals(resources.Find(id), resource))
            {
                return images[id] = id;
            }

            var dot = id.LastIndexOf('.');
            var extension = dot >= 0 ? id[(dot + 1)..] : resource.ContentType.Split('/')[^1];
            (resources, var added) = resources.Add(resource, extension);
            return images[id] = added;
        }

        Block MapBlock(Block block) => block switch
        {
            Paragraph paragraph => MapParagraph(paragraph),
            Table table => MapTable(table),
            PreservedBlock preserved => new Paragraph(null, [new TextRun(preserved.Text)]),
            _ => block,
        } with { Field = whole ? block.Field : null };

        Table MapTable(Table table)
        {
            if (table.StyleId is { } id && !styles.TableBorders.ContainsKey(id))
            {
                table = table with { StyleId = null, Borders = clipping.Styles.BordersOf(table) };
            }

            table = table with
            {
                Rows = [.. table.Rows.Select(row => Strip(row with
                {
                    Cells = [.. row.Cells.Select(cell => Strip(cell with { Blocks = [.. cell.Blocks.Select(MapBlock)] }))],
                }))],
            };
            return Strip(table);
        }

        Paragraph MapParagraph(Paragraph paragraph)
        {
            if (paragraph.Unlisted && clipping.Styles.Resolve(paragraph.StyleId).HeadingLevel is { } level
                && styles.Paragraphs.Values.FirstOrDefault(s => s.UnlistedLevel == level && s.Id != Fields.ContentsHeading) is { } unlisted)
            {
                paragraph = paragraph with { StyleId = unlisted.Id };
            }

            var fold = paragraph.StyleId is { } id && !styles.Paragraphs.ContainsKey(id) && clipping.Styles.Paragraphs.TryGetValue(id, out var style)
                ? style
                : null;
            if (fold is not null)
            {
                paragraph = Fold(paragraph, fold);
            }

            var inlines = ImmutableArray.CreateBuilder<Inline>();
            var format = default(RunFormat);
            var cited = false;
            foreach (var inline in paragraph.Inlines)
            {
                if (inline is PreservedInline { Kind: PreservedInline.Citation } bracket)
                {
                    // «[1, 2]»: el número de un párrafo ya trae sus corchetes, así que se cita «[1], [2]», como Word.
                    cited = bracket.Text == "[" || (cited && bracket.Text != "]");
                    if (bracket.Text is "[" or "]")
                    {
                        continue;
                    }
                }

                if (MapInline(cited && inline is TextRun { Field: not null } number ? number with { Text = $"[{number.Text}]" } : inline) is not { } mapped)
                {
                    continue;
                }

                if (inline is PreservedInline && mapped is TextRun text)
                {
                    // Un elemento conservado que queda en su texto toma el formato del texto de antes.
                    mapped = text with { Format = ((PreservedInline)inline).Format is var own && own != default ? own : format };
                }
                else if (mapped is TextRun run)
                {
                    format = run.Format;
                    if (fold is not null)
                    {
                        mapped = run with { Format = Fold(run.Format, fold) };
                    }
                }

                inlines.Add(mapped);
            }

            paragraph = paragraph with
            {
                Inlines = inlines.ToImmutable(),
                List = paragraph.List is { List: > 0 } item ? item with { List = List(item.List) } : paragraph.List,
            };
            return Strip(paragraph);
        }

        Inline? MapInline(Inline inline)
        {
            switch (inline)
            {
                case Image image:
                    // Siempre como imagen nueva: la copia necesita su propio identificador de dibujo.
                    return image with { ResourceId = Picture(image.ResourceId), Origin = null, Wrapper = null };
                case PreservedInline { Shape: { } shape } preserved:
                    return preserved with { Shape = MapShape(shape), Origin = null, Wrapper = null };
                case PreservedInline preserved:
                    // Lo conservado (marcadores, comentarios, notas) lleva identificadores únicos o bytes de otro
                    // archivo: la copia solo se queda con su texto.
                    return preserved.Text.Length > 0 ? new TextRun(preserved.Text) { Wrapper = LinkOf(preserved) } : null;
                case IndexEntry entry:
                    return entry with { Origin = null, Wrapper = null }; // Sus marcas de campo no vienen: se escribe entera.
                case Bookmark bookmark:
                    return whole ? new Bookmark(bookmark.Name, bookmark.IsEnd) : null;
                case CommentMark mark:
                    return comments.TryGetValue(mark.Id, out var marked) ? new CommentMark(marked, mark.IsEnd) : null;
                case Comment comment:
                    // Lo normal es que un comentario se quede donde se escribió y la copia lleve solo el texto.
                    return comments.TryGetValue(comment.Id, out var number)
                        ? comment with { Id = number, ParentId = comment.ParentId is { } parent ? comments.GetValueOrDefault(parent) : null, Blocks = CommentBlocks(document, comment.Text), Source = null, Origin = null, Wrapper = null }
                        : null;
                case Note note:
                    return note with { Blocks = [.. note.Blocks.Select(MapNote)], Origin = null, Wrapper = null };
                case TextRun { Wrapper: { } wrapper } when wrapper.Is(Wrapper.Deletion):
                    return null; // Texto eliminado con control de cambios: no se pega.
                default:
                    return Strip(inline);
            }
        }

        // Una nota copiada es otra nota: su contenido se escribe de nuevo.
        Block MapNote(Block block)
        {
            var outer = keep;
            keep = false;
            block = MapBlock(block);
            keep = outer;
            return block;
        }

        // Una forma pegada es nueva: su texto, sin orígenes, se escribe de nuevo; sus imágenes, con los recursos de aquí.
        Shape MapShape(Shape shape)
        {
            var outer = keep;
            keep = false;
            shape = shape with
            {
                Blocks = [.. shape.Blocks.Select(MapBlock)],
                Children = [.. shape.Children.Select(MapShape)],
                Picture = shape.Picture is { Length: > 0 } picture ? Picture(picture) : shape.Picture,
                FillPicture = shape.FillPicture is { Length: > 0 } fill ? Picture(fill) : null,
            };
            keep = outer;
            return shape;
        }

        // En el mismo archivo, párrafos, texto, tablas y ecuaciones se repiten con sus propiedades originales; los
        // envoltorios, salvo los vínculos, llevan identificadores únicos (cambios, controles) y se quitan.
        T Strip<T>(T node)
            where T : Node => (T)(((Node)node) with
            {
                Origin = keep ? node.Origin : null,
                Wrapper = keep && node.Wrapper is { Kind: Wrapper.Link, Outer: null } link ? link : LinkOf(node),
            });

        // El vínculo de otro archivo se crea de nuevo hacia el mismo sitio; uno a un marcador solo vale si este también viene.
        Wrapper? LinkOf(Node node)
        {
            for (var wrapper = node is Inline ? node.Wrapper : null; wrapper is not null; wrapper = wrapper.Outer)
            {
                if (wrapper is { Kind: Wrapper.Link, Target: { } target } && (whole || !target.StartsWith('#')))
                {
                    return new Wrapper(Wrapper.Link) { Target = target, IsPlain = wrapper.IsPlain };
                }
            }

            return null;
        }

        var blocks = clipping.Blocks.Select(MapBlock).ToImmutableArray();
        return (document with { Styles = styles, Resources = resources }, blocks);
    }

    /// <summary>Pasa el formato de párrafo de un estilo que el documento no tiene al formato directo del párrafo.</summary>
    private static Paragraph Fold(Paragraph paragraph, ParagraphStyle style)
    {
        var format = paragraph.Format;
        var spaced = format.LineSpacing is not null || format.ExactLineHeight is not null || format.MinimumLineHeight is not null;
        format = format with
        {
            SpaceBefore = format.SpaceBefore ?? style.SpaceBefore,
            SpaceAfter = format.SpaceAfter ?? style.SpaceAfter,
            LineSpacing = spaced ? format.LineSpacing : style.ExactLineHeight is null && style.MinimumLineHeight is null ? style.LineSpacing : null,
            ExactLineHeight = spaced ? format.ExactLineHeight : style.ExactLineHeight,
            MinimumLineHeight = spaced ? format.MinimumLineHeight : style.MinimumLineHeight,
            LeftIndent = format.LeftIndent ?? style.LeftIndent,
            RightIndent = format.RightIndent ?? style.RightIndent,
            FirstLineIndent = format.FirstLineIndent ?? style.FirstLineIndent,
        };
        return paragraph with { StyleId = null, Alignment = paragraph.Alignment ?? style.Alignment, Format = format, List = paragraph.List ?? style.List };
    }

    /// <summary>Pasa el formato de letra de un estilo que el documento no tiene al formato directo del texto.</summary>
    private static RunFormat Fold(RunFormat format, ParagraphStyle style) => format with
    {
        Bold = format.Bold || (style.Bold && !format.Off.HasFlag(RunToggles.Bold)),
        Italic = format.Italic || (style.Italic && !format.Off.HasFlag(RunToggles.Italic)),
        Font = format.Font ?? style.FontFamily,
        Size = format.Size ?? style.FontSize,
        Color = format.Color ?? style.Color,
    };
}
