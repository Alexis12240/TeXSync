using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Pdfium;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// El menú del clic derecho. Arriba, lo que se usa a cada rato, en botones; debajo, solo lo que sirve para lo que hay bajo el
/// puntero: una palabra mal escrita, un vínculo, una tabla, una imagen, un gráfico, una diapositiva, el código o un PDF.
/// </summary>
public sealed partial class MainWindow
{
    private void BuildContextMenu()
    {
        Pages.ContextFlyout = AtPointer(Gallery(FillContextMenu, Pages.SelectedRectangle));
        Strip.ContextFlyout = AtPointer(Gallery(FillSlideMenu));
        _code.ContextFlyout = AtPointer(Gallery(FillCodeMenu));
    }

    private static GalleryFlyout AtPointer(GalleryFlyout menu)
    {
        menu.Placement = PlacementMode.Pointer;
        return menu;
    }

    private void FillContextMenu(Gallery menu)
    {
        if (Pages.Document is null)
        {
            menu.Title("No hay ningún documento abierto");
            return;
        }

        if (Pages.CurrentDrawing is { } drawing)
        {
            FillDrawingMenu(menu, drawing);
            return;
        }

        if (Pages.OnSlide)
        {
            FillSlideMenu(menu);
            return;
        }

        FillSpelling(menu);
        FillClipboard(menu);
        FillLetters(menu);
        if (Pages.HasPressedEquation)
        {
            menu.Rule();
            menu.Command("\ue3c9", "Editar la ecuación...", () => _ = Pages.EditPressedEquationAsync());
        }

        if (Pages.HasPressedRevision)
        {
            menu.Title("Cambio registrado");
            menu.Command("\ue5ca", "Aceptar el cambio", () => Pages.ResolveRevision(accept: true));
            menu.Command("\ue5cd", "Rechazar el cambio", () => Pages.ResolveRevision(accept: false));
        }

        if (Pages.InTable)
        {
            FillTableOptions(menu);
        }

        if (Pages.WrittenShape is not null)
        {
            FillWrittenShape(menu);
        }

        if (Pages.InHeaderFooter)
        {
            FillHeaderMenu(menu);
        }

        FillLink(menu);
        FillComment(menu);
        FillLetterDialogs(menu);
    }

    // ---- Texto ----

    /// <summary>Como en Word, una palabra mal escrita pone arriba sus sugerencias.</summary>
    private void FillSpelling(Gallery menu)
    {
        if (Pages.MisspellingAtCaret is not ({ } word, var language))
        {
            return;
        }

        FillSuggestions(menu, word, language, suggestion => Pages.ReplaceMisspelling(suggestion), () => Pages.IgnoreWord(word));
    }

    /// <summary>Las sugerencias para una palabra, en las páginas o en el código; agregarla vale para los dos.</summary>
    private void FillSuggestions(Gallery menu, string word, string? language, Action<string> replace, Action ignore)
    {
        var suggestions = Spelling.Suggest(word, language);
        menu.Title(suggestions.Count > 0 ? $"En vez de «{word}»" : $"Sin sugerencias para «{word}»");
        foreach (var suggestion in suggestions)
        {
            menu.Word(suggestion, () => replace(suggestion));
        }

        menu.Command("\ue8f5", "Omitir todas", () =>
        {
            ignore();
            CheckCode();
        });
        menu.Command("\ue02e", "Agregar al diccionario", () =>
        {
            Spelling.Add(word);
            Pages.RecheckSpelling();
            _spelled = [];
            CheckCode();
        });
        menu.Rule();
    }

    private void FillClipboard(Gallery menu, params Choice?[] more)
    {
        var selected = Pages.CanCopy;
        menu.Bar(
        [
            new("Cortar (Ctrl+X)", RibbonPieces.Glyph("\ue14e"), () => _ = Pages.CutAsync()) { Enabled = selected },
            new("Copiar (Ctrl+C)", RibbonPieces.Glyph("\ue14d"), () => _ = Pages.CopyAsync()) { Enabled = selected },
            new("Pegar (Ctrl+V)", RibbonPieces.Glyph("\ue14f"), () => _ = Pages.PasteAsync()),
            new("Pegar solo el texto", RibbonPieces.Glyph("\ue26c"), () => _ = Pages.PasteAsync(textOnly: true)),
            .. more,
        ]);
    }

    private void FillLetters(Gallery menu)
    {
        var format = Pages.CurrentFormat;
        Choice Toggle(string name, string icon, FormatToggle toggle) =>
            new(name, RibbonPieces.Glyph(icon), () => Pages.ToggleFormat(toggle)) { Chosen = format?.Has(toggle) == true };
        menu.Bar(
        [
            Toggle("Negrita (Ctrl+B)", "\ue238", FormatToggle.Bold),
            Toggle("Cursiva (Ctrl+I)", "\ue23f", FormatToggle.Italic),
            Toggle("Subrayado (Ctrl+U)", "\ue249", FormatToggle.Underline),
            null,
            new("Color del resaltado", RibbonPieces.Glyph("\ue22b", _highlight is { } highlight ? Swatch(highlight) : Brushes.Transparent), () => { }) { Page = FillHighlightColors },
            new("Color de la letra", RibbonPieces.Glyph("\ue23c", Swatch(_fontColor ?? "000000")), () => { }) { Page = FillFontColors },
            new("Copiar el formato", RibbonPieces.Glyph("\ue243"), () => Pages.PickFormat()),
        ]);
    }

    private void FillLetterDialogs(Gallery menu)
    {
        menu.Rule();
        menu.Command("\ue165", "Fuente...", OpenFontDialog);
        menu.Command("\uf865", "Párrafo...", OpenParagraphDialog);
    }

    /// <summary>El vínculo del cursor, o poner uno.</summary>
    private void FillLink(Gallery menu)
    {
        if (Pages.LinkAtCaret() is not { } target)
        {
            menu.Rule();
            menu.Command("\ue157", "Poner un vínculo...", EditLink);
            return;
        }

        menu.Title("Vínculo");
        menu.Add(new TextBlock { Classes = { "detail" }, Text = target.StartsWith('#') ? $"Lleva a «{target[1..]}», en este documento" : target, MaxWidth = 250, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Margin = new Avalonia.Thickness(8, 0, 8, 4) });
        menu.Command("\ue89e", "Abrir", () => Pages.FollowLink(target));
        menu.Command("\ue3c9", "Editar...", EditLink);
        menu.Command("\ue16f", "Quitar el vínculo", Pages.RemoveLink);
    }

    private void FillComment(Gallery menu)
    {
        if (!CommentsAside && Pages.CommentAtCaret is { } comment)
        {
            menu.Command("\ue0b9", "Ver el comentario", () => OpenComment(comment.ParentId ?? comment.Id));
            menu.Command("\ue872", "Eliminar el comentario", () => Pages.RemoveComment(comment));
        }
        else if (!Pages.InHeaderFooter && !Pages.InNote)
        {
            menu.Command("\ue0b9", "Comentar...", NewComment);
        }
    }

    // ---- Tabla ----

    private void FillTableOptions(Gallery menu)
    {
        menu.Title("Tabla");
        menu.Tiles(4,
        [
            new("Fila arriba", Sketches.InsertIntoTable(rows: true, after: false), () => Pages.InsertRows(below: false)),
            new("Fila debajo", Sketches.InsertIntoTable(rows: true, after: true), () => Pages.InsertRows(below: true)),
            new("Columna antes", Sketches.InsertIntoTable(rows: false, after: false), () => Pages.InsertColumns(right: false)),
            new("Columna después", Sketches.InsertIntoTable(rows: false, after: true), () => Pages.InsertColumns(right: true)),
        ]);
        menu.More("\ue872", "Eliminar", FillTableDeletion);
        menu.More("\ue23a", "Color de las celdas", FillCellColors);
        menu.More("\ue228", "Bordes", FillCellBorders);
        if (Pages.CanMergeCells)
        {
            menu.Command("\uf82e", "Combinar celdas", Pages.MergeCells);
        }

        menu.Command("\uf4fc", "Dividir celdas...", ShowSplitCells);
        menu.More("\ue14f", "Pegar una tabla", paste => paste.Rows(
        [
            new("Sobre las celdas", null, () => _ = Pages.PasteAsync(table: TablePaste.Overwrite)) { Detail = "Reemplaza lo que hay desde la del cursor" },
            new("Dentro de la celda", null, () => _ = Pages.PasteAsync(table: TablePaste.Nest)) { Detail = "Una tabla dentro de otra" },
            new("Como filas nuevas", null, () => _ = Pages.PasteAsync(table: TablePaste.InsertRows)) { Detail = "Entran encima de la fila del cursor" },
        ]));
        menu.Command("\ue162", "Seleccionar la tabla", Pages.SelectTable);
    }

    /// <summary>Dividir celdas desde el menú contextual: el mismo formulario que en Disposición, junto al puntero.</summary>
    private void ShowSplitCells()
    {
        var flyout = new SoftFlyout { Placement = PlacementMode.Pointer };
        flyout.Content = SplitForm(flyout);
        flyout.ShowAt(Pages, showAtPointer: true);
    }

    // ---- Encabezado y pie ----

    private void FillHeaderMenu(Gallery menu)
    {
        var footer = Pages.InFooter;
        menu.Title(footer ? "Pie de página" : "Encabezado");
        menu.Command("\ue262", "Poner aquí el número de página", Pages.InsertPageNumber);
        menu.Command("\ue872", footer ? "Quitar el pie de página" : "Quitar el encabezado", () => Pages.RemoveHeaderFooter(footer), Pages.HasHeaderFooter(footer));
        menu.Command("\ue5cd", "Volver al documento", Pages.CloseHeaderFooter);
    }

    // ---- Imágenes, gráficos, SmartArt y formas ----

    /// <summary>Escribiendo en una forma, lo que se le hace a ella: con mucho texto casi no queda borde donde pulsar.</summary>
    private void FillWrittenShape(Gallery menu)
    {
        menu.Title("Forma");
        if (Pages.CurrentPaint is { } paint)
        {
            menu.More("\ue40a", "Estilo", Trying(FillShapeStyles));
            FillPaint(menu, paint);
        }

        menu.Command("\ue162", "Seleccionar la forma", Pages.SelectWrittenShape);
    }

    private void FillPaint(Gallery menu, Shape paint)
    {
        menu.More("\ue23a", "Relleno", Trying(FillShapeFill), ShapePaint.CanFill(paint));
        menu.More("\ue22b", "Contorno", Trying(FillShapeLine));
    }

    /// <summary>Una página cuyas opciones se aplican sin cerrar el menú.</summary>
    private static Action<Gallery> Trying(Action<Gallery> fill) => menu =>
    {
        menu.Stays = true;
        fill(menu);
    };

    private void FillDrawingMenu(Gallery menu, Inline drawing)
    {
        FillClipboard(menu, null, new Choice("Eliminar (Supr)", RibbonPieces.Glyph("\ue872"), Pages.DeleteSelected));

        // El menú sale al lado de lo elegido: se va viendo cómo queda.
        menu.Stays = true;
        if (Pages.CurrentChart is { } chart)
        {
            menu.Rule();
            menu.Command("\ue3ec", "Editar los datos...", () => _ = Pages.EditChartAsync());
            menu.Title("Tipo de gráfico");
            menu.Tiles(4, ChartDialog.AllTypes.Select(t => new Choice($"{t.Group}: {t.Name.ToLower(System.Globalization.CultureInfo.CurrentCulture)}", Sketches.Chart(t.Kind, t.Stacked, t.Percent, 0.8), () => Pages.SetChart(t.Apply(chart))) { Chosen = t.Is(chart) }), named: false);
        }
        else if (Pages.CurrentDiagramText is { } lines)
        {
            menu.Rule();
            menu.Command("\ue3c9", "Editar el texto...", () => _ = Pages.EditDiagramTextAsync(), !lines.IsEmpty);
        }

        if (Pages.CanFrame)
        {
            menu.Rule();
            if (Pages.CanCrop)
            {
                menu.Command("\ue3be", "Recortar", ToggleCrop);
            }

            if (Pages.IsCropped)
            {
                menu.Command("\ue3f4", "Mostrar entera", Pages.ClearCrop);
            }

            menu.More("\ue3d9", "Marco", Trying(frames => FillFrames(frames, 3)));
        }

        if (Pages.CurrentPaint is { } paint)
        {
            menu.Title("Estilo");
            FillShapeStyles(menu);
            FillPaint(menu, paint);
        }

        // En una diapositiva todo está suelto: no hay texto alrededor.
        var full = drawing is TeXSync.Model.Image;
        if (!Pages.HasSlides)
        {
            if (full)
            {
                menu.Title("Texto alrededor");
                FillWraps(menu);
            }
            else
            {
                menu.Rule();
                menu.More("\ue25b", "Texto alrededor", Trying(FillWraps));
            }
        }

        if (Pages.CurrentPlacement is not null)
        {
            menu.More("\ue53b", "Orden", Trying(order => order.Tiles(4,
            [
                new("Al frente", Sketches.Order(2), () => Pages.Arrange(Arrangement.BringToFront)) { Detail = "Delante de todo" },
                new("Adelante", Sketches.Order(1), () => Pages.Arrange(Arrangement.BringForward)) { Detail = "Un puesto hacia delante" },
                new("Atrás", Sketches.Order(1), () => Pages.Arrange(Arrangement.SendBackward)) { Detail = "Un puesto hacia atrás" },
                new("Al fondo", Sketches.Order(0), () => Pages.Arrange(Arrangement.SendToBack)) { Detail = "Detrás de todo" },
            ])));
        }

        if (Pages.CanGroup || Pages.CanUngroup)
        {
            menu.Rule();
            if (Pages.CanGroup)
            {
                menu.Command("\ue65b", "Agrupar", Pages.Group);
            }

            if (Pages.CanUngroup)
            {
                menu.Command("\ueae5", "Desagrupar", Pages.Ungroup);
            }
        }
    }

    private void FillWraps(Gallery menu) =>
        menu.Tiles(4, WrapOptions.Select(o => new Choice(o.Short, Sketches.Wrap(o.Wrap), () => Pages.WrapDrawing(o.Wrap)) { Detail = o.Use, Chosen = Pages.CurrentPlacement?.Wrap == o.Wrap }));

    // ---- Diapositivas ----

    private void FillSlideMenu(Gallery menu)
    {
        if (!Pages.HasSlides)
        {
            return;
        }

        var hidden = Pages.Document?.IsHidden(Pages.CaretPage - 1) == true;
        menu.Title($"Diapositiva {Pages.CaretPage}");
        menu.Bar(
        [
            new("Duplicar", RibbonPieces.Glyph("\ue14d"), Pages.DuplicateSlide),
            new("Pegar", RibbonPieces.Glyph("\ue14f"), () => _ = Pages.PasteAsync()),
            null,
            new("Mover hacia el principio", RibbonPieces.Glyph("\ue5d8"), () => Pages.MoveSlide(-1)) { Enabled = Pages.CaretPage > 1 },
            new("Mover hacia el final", RibbonPieces.Glyph("\ue5db"), () => Pages.MoveSlide(1)) { Enabled = Pages.CaretPage < Pages.PageCount },
            null,
            new("Eliminar", RibbonPieces.Glyph("\ue872"), Pages.RemoveSlide) { Enabled = Pages.PageCount > 1 },
        ]);
        FillNewSlides(menu);
        menu.Rule();
        menu.Command("\ue037", "Presentar desde aquí", () => Present(fromStart: false));
        menu.Command(hidden ? "\ue8f4" : "\ue8f5", hidden ? "Mostrar al presentar" : "Ocultar al presentar", () => Pages.HideSlide(!hidden));
    }

    // ---- Código ----

    private void FillCodeMenu(Gallery menu)
    {
        var editable = !_code.ReadOnly;
        var at = _code.Caret;
        if (editable && IsLatex && _problems.FirstOrDefault(p => at >= p.Start && at <= p.Start + p.Length) is { } problem)
        {
            menu.Title(problem.Title);
            if (problem.Fix is { } fix)
            {
                menu.Word(fix.Name, () => FixProblem(problem));
            }

            menu.Command("\ue8ce", "Ver los problemas", () => ShowProblems(true));
            menu.Rule();
        }

        if (editable && IsLatex)
        {
            FillCodeSpelling(menu);
        }

        var selected = _code.Selected.Length > 0;
        menu.Bar(
        [
            new("Cortar (Ctrl+X)", RibbonPieces.Glyph("\ue14e"), _code.Cut) { Enabled = selected && editable },
            new("Copiar (Ctrl+C)", RibbonPieces.Glyph("\ue14d"), _code.Copy) { Enabled = selected },
            new("Pegar (Ctrl+V)", RibbonPieces.Glyph("\ue14f"), _code.Paste) { Enabled = editable },
            new("Seleccionar todo (Ctrl+A)", RibbonPieces.Glyph("\ue162"), _code.SelectAll),
        ]);
        if (!editable || !IsLatex)
        {
            return;
        }

        Choice Wrapped(string name, string icon, string before, string after) => new(name, RibbonPieces.Glyph(icon), () => _code.Wrap(before, after));
        menu.Bar(
        [
            Wrapped("Negrita (Ctrl+B)", "\ue238", "\\textbf{", "}"),
            Wrapped("Cursiva (Ctrl+I)", "\ue23f", "\\textit{", "}"),
            Wrapped("Subrayado (Ctrl+U)", "\ue249", "\\underline{", "}"),
            Wrapped("Letra de máquina", "\ue86f", "\\texttt{", "}"),
            Wrapped("Fórmula en el texto", "\ue24a", "$", "$"),
        ]);
        menu.Rule();
        menu.More("\ue24a", "Insertar una fórmula", formulas => FormulaSample.Fill(formulas,
            piece => _code.Wrap(piece.Split.Before, piece.Split.After),
            whole => _code.InsertBlock($"\\begin{{equation}}\n  {whole.Plain}|\n\\end{{equation}}")));
        menu.More("\ue145", "Insertar un bloque", blocks => blocks.Rows(CodeBlocks.Select(b => new Choice(b.Name, new TextBlock { Classes = { "icon" }, Text = b.Icon, Width = 24 }, () => _code.InsertBlock(b.Code)) { Detail = b.Use })));
        menu.Command("\ueb58", "Comentar o descomentar las líneas", _code.ToggleComment);
        menu.Command("\ue0b9", "Dejar un comentario para otros...", NewComment);
    }

    /// <summary>Lo que se inserta en el código desde el clic derecho; el cursor queda en <c>|</c>.</summary>
    private static readonly (string Name, string Use, string Icon, string Code)[] CodeBlocks =
    [
        ("Sección", "Un título que sale en el índice", "\ue264", "\\section{|}"),
        ("Lista con viñetas", "Cada punto empieza con \\item", "\ue241", "\\begin{itemize}\n  \\item |\n\\end{itemize}"),
        ("Lista numerada", "Se numera sola", "\ue242", "\\begin{enumerate}\n  \\item |\n\\end{enumerate}"),
        ("Ecuación", "En su propia línea, con número", "\ue24a", "\\begin{equation}\n  |\n\\end{equation}"),
        ("Figura", "Una imagen con su pie", "\ue3f4", "\\begin{figure}[ht]\n  \\centering\n  \\includegraphics[width=0.7\\linewidth]{|}\n  \\caption{}\n\\end{figure}"),
        ("Tabla", "Dos columnas para empezar", "\ue265", "\\begin{table}[ht]\n  \\centering\n  \\begin{tabular}{ll}\n    \\hline\n    | &  \\\\\n    \\hline\n     &  \\\\\n    \\hline\n  \\end{tabular}\n  \\caption{}\n\\end{table}"),
    ];

    // ---- PDF ----

    private void FillPdfMenu(Gallery menu)
    {
        if (_pdf is not { } pdf)
        {
            return;
        }

        if (pdf.ChosenMark is { } mark)
        {
            var written = mark.Kind == PdfMarkKind.Note || mark.Text.Length > 0;
            menu.Title(mark.Kind switch { PdfMarkKind.Note => "Nota", PdfMarkKind.Highlight => "Resaltado", PdfMarkKind.Ink => "Dibujo", _ => "Marca" });
            if (written)
            {
                menu.Command("\ue0b9", "Ver el comentario", () => OpenComment(mark.Id));
            }

            menu.Command("\ue872", "Eliminar", () => pdf.RemoveNote(mark.Id));
        }
        else if (pdf.HasSelection)
        {
            menu.Bar(
            [
                new("Copiar (Ctrl+C)", RibbonPieces.Glyph("\ue14d"), () => _ = pdf.CopyAsync()),
                new("Comentar", RibbonPieces.Glyph("\ue266"), NewComment),
            ]);
            FillHighlighters(menu);
        }
        else
        {
            menu.Command("\ue266", "Poner una nota...", NewComment);
        }

        menu.Rule();
        menu.More("\ue41a", $"Página {pdf.PressedPage}", pages => FillPdfPages(pages, pdf.PressedPage));
    }

    /// <summary>Lo que se hace con una página entera, desde ella o desde su miniatura.</summary>
    private void FillPdfPages(Gallery menu, int page)
    {
        var pdf = _pdf!;
        Action On(Action action) => () =>
        {
            pdf.GoToPage(page);
            action();
        };
        menu.Title("Girar");
        menu.Tiles(3,
        [
            new("A la izquierda", Sketches.Turned(-90), On(() => pdf.RotatePage(3))),
            new("A la derecha", Sketches.Turned(90), On(() => pdf.RotatePage())),
            new("Media vuelta", Sketches.Turned(180), On(() => pdf.RotatePage(2))),
        ]);
        menu.Title("Página en blanco");
        menu.Tiles(3,
        [
            new("Antes de esta", Sketches.BlankPage(before: true), On(() => pdf.AddBlankPage(before: true))),
            new("Después de esta", Sketches.BlankPage(before: false), On(() => pdf.AddBlankPage())),
        ]);
        menu.Rule();
        menu.Command("\ue5d8", "Mover hacia el principio", On(() => pdf.MovePage(-1)), page > 1);
        menu.Command("\ue5db", "Mover hacia el final", On(() => pdf.MovePage(1)), page < pdf.PageCount);
        menu.Command("\ue0b6", "Extraer páginas...", On(ExtractPdfPages));
        menu.Command("\ue872", "Eliminar la página", On(RemovePdfPage), pdf.PageCount > 1);
    }
}
