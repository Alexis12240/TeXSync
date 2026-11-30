// SPDX-License-Identifier: Apache-2.0
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using TeXSync.App.Controls;
using TeXSync.App.Views;
using TeXSync.Core.Services;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private void BuildWordCommands(DocumentPane pane)
    {
        var ribbon = pane.WordToolbar;
        ribbon.AddGroup(WordRibbonTab.Home, "Fuente",
            Choices("Cambiar mayúsculas", ("MAYÚSCULAS", () => MapText(pane, text => text.ToUpperInvariant())),
                ("minúsculas", () => MapText(pane, text => text.ToLowerInvariant()))),
            Measure("Tamaño", 8, 72, 16, value => FormatWord(pane, "Size", value.ToString("0", System.Globalization.CultureInfo.InvariantCulture))));
        ribbon.AddGroup(WordRibbonTab.Home, "Párrafo",
            Command("Viñetas", () => MapText(pane, text => ListText(text, ordered: false))),
            Command("Numeración", () => MapText(pane, text => ListText(text, ordered: true))),
            Choices("Alineación", ("Izquierda", () => AlignText(TextAlignment.Left)), ("Centro", () => AlignText(TextAlignment.Center)),
                ("Derecha", () => AlignText(TextAlignment.Right)), ("Justificado", () => AlignText(TextAlignment.Justify))));
        ribbon.AddGroup(WordRibbonTab.Home, "Estilos",
            Gallery(["Normal", "Sin espaciado", "Título 1", "Título 2", "Título", "Subtítulo", "Énfasis sutil"], index =>
            {
                if (index == 6) FormatWord(pane, "Italic");
                else if (index < 2) FormatWord(pane, "", toggle: true, paragraph: true);
                else FormatWord(pane, "Heading", new[] { "1", "2", "title", "subtitle" }[index - 2], paragraph: true);
            }));
        ribbon.AddGroup(WordRibbonTab.Home, "Edición",
            Command("Buscar", () => FindWord(pane, false)), Command("Reemplazar", () => FindWord(pane, true)),
            Command("Seleccionar todo", () => EditField(pane, field => field.SelectAll())),
            Command("Editor", () => _ = RunWindowAction(() => ReviewWordAsync(pane))));

        ribbon.AddGroup(WordRibbonTab.Insert, "Páginas", Command("Página en blanco", () => BreakWordPage(pane)),
            Command("Portada", () => _ = RunWindowAction(() => InsertCoverAsync(pane))));
        ribbon.AddGroup(WordRibbonTab.Insert, "Tablas", TableGrid(pane));
        ribbon.AddGroup(WordRibbonTab.Insert, "Ilustraciones",
            Choices("Formas", ("Rectángulo", () => InsertShape(pane, WordVisualShape.Rectangle)),
                ("Elipse", () => InsertShape(pane, WordVisualShape.Ellipse)), ("Triángulo", () => InsertShape(pane, WordVisualShape.Triangle))),
            Choices("Íconos", ("✓", () => AddText(pane, "✓")), ("★", () => AddText(pane, "★")), ("→", () => AddText(pane, "→"))));
        ribbon.AddGroup(WordRibbonTab.Insert, "Comentarios y símbolos",
            Command("Nuevo comentario", () => OnAddComment(ribbon, new RoutedEventArgs())),
            Choices("Símbolo", ("π", () => AddText(pane, "π")), ("α", () => AddText(pane, "α")),
                ("°", () => AddText(pane, "°")), ("±", () => AddText(pane, "±"))),
            Command("Fecha", () => AddText(pane, DateTime.Today.ToString("d", System.Globalization.CultureInfo.CurrentCulture))));
        ribbon.AddGroup(WordRibbonTab.Insert, "Encabezado y pie",
            Command("Encabezado", () => _ = RunWindowAction(() => EditWordPageTextAsync("Encabezado", options => options.Header,
                (page, value) => page with { Header = value }))),
            Command("Pie de página", () => _ = RunWindowAction(() => EditWordPageTextAsync("Pie de página", options => options.Footer,
                (page, value) => page with { Footer = value }))),
            Command("Número de página", () => UpdateWordOptions(page => page with { NumberPages = !page.NumberPages })));

        ribbon.AddGroup(WordRibbonTab.Design, "Temas de documento",
            Gallery(["Académico clásico", "IEEE doble columna", "Moderno Sans", "Tesis formal", "Memo ejecutivo"],
                theme => ApplyWordTheme(pane, (WordDocumentTheme)theme)));
        ribbon.AddGroup(WordRibbonTab.Design, "Fondo de página",
            Choices("Color de página", ("Blanco", () => UpdateWordOptions(page => page with { Color = "FFFFFF" })),
                ("Marfil", () => UpdateWordOptions(page => page with { Color = "FFFFF0" })),
                ("Tema actual", () => UpdateWordOptions(page => page with { Color = "" }))),
            Command("Marca de agua", () => _ = RunWindowAction(() => EditWordPageTextAsync("Marca de agua", options => options.Watermark,
                (page, value) => page with { Watermark = value }))),
            Command("Bordes de página", () =>
            {
                foreach (var sheet in pane.WordPages.Children.OfType<Border>())
                    sheet.BorderThickness = new Thickness(sheet.BorderThickness.Left > 1 ? 1 : 3);
            }));

        ribbon.AddGroup(WordRibbonTab.Layout, "Configurar página",
            Choices("Orientación", ("Vertical", () => Paper(false, pane.WordLetter)), ("Horizontal", () => Paper(true, pane.WordLetter))),
            Choices("Tamaño", ("A4", () => Paper(pane.WordLandscape, false)), ("Carta", () => Paper(pane.WordLandscape, true))),
            Measure("Márgenes (pt)", 20, 125, pane.WordMargin, value => UpdateWordOptions(page => page with { Margin = (ushort)value })),
            Choices("Columnas", ("Una", () => ColumnCount(1)), ("Dos", () => ColumnCount(2)), ("Tres", () => ColumnCount(3)),
                ("Cuatro", () => ColumnCount(4))),
            Command("Números de línea", () => UpdateWordOptions(page => page with { NumberLines = !page.NumberLines })),
            Command("Salto de página", () => BreakWordPage(pane)));
        ribbon.AddGroup(WordRibbonTab.Layout, "Párrafo",
            Measure("Sangría", 0, 96, 0, value => EditField(pane, field => field.Padding = new Thickness(value, 0, 0, 3))),
            Measure("Espaciado después", 0, 64, 0, value => EditField(pane, field => field.Margin = new Thickness(0, 0, 0, value))));
        ribbon.AddGroup(WordRibbonTab.Layout, "Organizar", ObjectPicker(pane), LayerPicker(pane), WrapPicker(pane), AlignPicker(pane), GroupPicker(pane));

        var insertCitation = Command("Insertar cita", () => OpenQuickCitation(ribbon));
        ribbon.AddGroup(WordRibbonTab.References, "Citas y bibliografía", insertCitation,
            Command("Administrar fuentes", () => _ = RunWindowAction(() => ShowCitationManagerAsync())),
            Choices("Estilo", ("APA", () => ApplyStyle(BibliographyStyle.Apa)), ("IEEE", () => ApplyStyle(BibliographyStyle.Ieee)),
                ("BibTeX", () => ApplyStyle(BibliographyStyle.Bibtex))),
            Command("Ver bibliografía", () => SetNavigationTab(1)));
        ribbon.AddGroup(WordRibbonTab.References, "Títulos y referencias",
            Command("Pie de figura", () => ToggleSelectedCaption(pane)),
            Command("Mostrar en LaTeX", () =>
            {
                if (SelectedFigure(pane) is { } selected) RevealLinkedSource(pane, asset: (uint)selected.Asset);
            }));

        ribbon.AddGroup(WordRibbonTab.Review, "Revisión",
            Command("Ortografía", () => _ = RunWindowAction(() => ReviewWordAsync(pane))),
            Command("Sinónimos", () => _ = RunWindowAction(() => ShowWordSynonymsAsync(pane))),
            Command("Contar palabras", () =>
            {
                var text = document.Render(640).Text;
                FileStatus.Text = $"{text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length} palabras · {text.Length} caracteres";
            }),
            Choices("Idioma", ("Español (México)", () => SetLanguage("es-MX")), ("Español (España)", () => SetLanguage("es-ES")),
                ("Inglés (EE. UU.)", () => SetLanguage("en-US"))),
            Command("Autoformato", () =>
            {
                pane.WordAutoFormat = !pane.WordAutoFormat;
                FileStatus.Text = pane.WordAutoFormat ? "Autoformato activado." : "Autoformato desactivado.";
            }));
        ribbon.AddGroup(WordRibbonTab.Review, "Comentarios", Command("Nuevo", () => OnAddComment(ribbon, new RoutedEventArgs())),
            Command("Mostrar", () => OnToggleComments(ribbon, new RoutedEventArgs())));

        ribbon.AddGroup(WordRibbonTab.View, "Vistas", Choices("Modo", ("Lectura", () => ReadMode(true)), ("Impresión", () => ReadMode(false))),
            Choices("Movimiento", ("Vertical", () => SetWordParallel(pane, false)), ("En paralelo", () => SetWordParallel(pane, true))));
        ribbon.AddGroup(WordRibbonTab.View, "Mostrar", Command("Regla", () => SetWordRuler(!showWordRuler)),
            Command("Cuadrícula", () => { pane.WordGridLines = !pane.WordGridLines; ReflowWord(pane); }),
            Command("Navegación", () => OnToggleNavigation(NavigationToggle, new RoutedEventArgs())));
        ribbon.AddGroup(WordRibbonTab.View, "Zoom", Command("100 %", () => SetZoom(pane, 100)),
            Command("Una página", () => SetZoom(pane, 75)), Command("Varias páginas", () => SetZoom(pane, 50)),
            Command("Ancho de página", () => SetZoom(pane, 100)));

        ribbon.AddGroup(WordRibbonTab.Picture, "Imagen", Command("Recortar en lienzo", () =>
            {
                pane.WordCropMode = !pane.WordCropMode;
                PresentWordVisuals(pane);
            }),
            Command("Restablecer recorte", () => UpdateSelectedFigure(pane, (revision, asset, _) => document.SetFigureCrop(revision, asset, null))),
            Command("Pie opcional", () => ToggleSelectedCaption(pane)),
            Measure("Ancho (% de textwidth)", 5, 100, 65, value => UpdateVisual(pane, visual => visual with { WidthPercent = (byte)value })));
        ribbon.AddGroup(WordRibbonTab.Picture, "Organizar", ObjectPicker(pane), LayerPicker(pane), FramePicker(pane), WrapPicker(pane), AlignPicker(pane), GroupPicker(pane),
            Command("Posición libre", () => UpdateVisual(pane, visual => visual with { Wrap = WordFigureWrap.InFrontOfText })),
            Measure("Girar", -360, 360, 0, value => UpdateVisual(pane, visual => visual with { Rotation = (short)value })));
        ribbon.AddGroup(WordRibbonTab.Shape, "Forma", ObjectPicker(pane), LayerPicker(pane), FramePicker(pane), AlignPicker(pane), WrapPicker(pane), GroupPicker(pane),
            Measure("Girar", -360, 360, 0, value => UpdateVisual(pane, visual => visual with { Rotation = (short)value })),
            Measure("Ancho (%)", 5, 100, 30, value => UpdateVisual(pane, visual => visual with { WidthPercent = (byte)value })));
        ribbon.AddGroup(WordRibbonTab.Table, "Diseño de tabla",
            Choices("Estilo", ("Cuadrícula", () => SetWordTableLook(pane, style: WordTableStyle.Grid)),
                ("Encabezado", () => SetWordTableLook(pane, style: WordTableStyle.Header)),
                ("Filas alternas", () => SetWordTableLook(pane, style: WordTableStyle.Banded)),
                ("Sin bordes", () => SetWordTableLook(pane, style: WordTableStyle.Borderless))),
            Choices("Ancho", ("100 %", () => SetWordTableLook(pane, width: 100)),
                ("75 %", () => SetWordTableLook(pane, width: 75)), ("50 %", () => SetWordTableLook(pane, width: 50))));
        ribbon.AddGroup(WordRibbonTab.Table, "Filas y columnas",
            Command("Agregar fila", () => ChangeTable(pane, (rows, _) => rows.Add(Enumerable.Repeat("", rows[0].Count).ToList()))),
            Command("Agregar columna", () => ChangeTable(pane, (rows, _) => rows.ForEach(row => row.Add("")))),
            Command("Eliminar fila", () => ChangeTable(pane, (rows, selection) => { if (rows.Count > 1) rows.RemoveAt(Math.Min(selection.Row, rows.Count - 1)); })),
            Command("Eliminar columna", () => ChangeTable(pane, (rows, selection) =>
            {
                if (rows[0].Count > 1) rows.ForEach(row => row.RemoveAt(Math.Min(selection.Column, row.Count - 1)));
            })));

        AddWordAuthoringCommands(pane);

        void AlignText(TextAlignment alignment) => FormatWord(pane, "Alignment", alignment.ToString(), paragraph: true);
        void Paper(bool landscape, bool letter) => UpdateWordOptions(page => page with { Landscape = landscape, Letter = letter });
        void ColumnCount(byte count) => UpdateWordOptions(page => page with { Columns = count });
        void ReadMode(bool reading) { pane.WordReadMode = reading; ReflowWord(pane); }
        void SetLanguage(string name) => UpdateWordOptions(page => page with { Language = name });
        void ApplyStyle(BibliographyStyle style) { document.SetCitationStyle(WordRevision(), style); BibliographyChanged(); }
    }

    private static Button Command(string label, Action invoke)
    {
        var button = new Button { Content = label, AllowFocusOnInteraction = false, MinHeight = 29, Padding = new Thickness(6, 2, 6, 2) };
        button.Click += (_, _) => invoke();
        return button;
    }

    private static Button Choices(string label, params (string Name, Action Invoke)[] choices)
    {
        var button = new Button { Content = label + " ▾", AllowFocusOnInteraction = false };
        var menu = new MenuFlyout();
        foreach (var (name, invoke) in choices)
        {
            var item = new MenuFlyoutItem { Text = name };
            item.Click += (_, _) => invoke();
            menu.Items.Add(item);
        }
        button.Flyout = menu;
        return button;
    }

    private static NumberBox Measure(string label, double min, double max, double initial, Action<double> change)
    {
        var number = new NumberBox { Header = label, Minimum = min, Maximum = max, Value = initial,
            Width = 100, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        number.ValueChanged += (_, args) => { if (double.IsFinite(args.NewValue)) change(args.NewValue); };
        return number;
    }

    private static GridView Gallery(string[] names, Action<int> select)
    {
        var view = new GridView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true,
            MaxHeight = 68 };
        for (var index = 0; index < names.Length; index++)
        {
            var card = new StackPanel { Tag = index, Width = 82, Spacing = 2, Children =
                { new TextBlock { Text = "Aa", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 18 },
                    new TextBlock { Text = names[index], FontSize = 10, TextWrapping = TextWrapping.Wrap } } };
            view.Items.Add(card);
        }
        view.ItemClick += (_, args) => { if (args.ClickedItem is FrameworkElement { Tag: int index }) select(index); };
        return view;
    }

    private void MapText(DocumentPane pane, Func<string, string> map) => EditField(pane, field =>
    {
        if (field.IsReadOnly) return;
        if (field.SelectionLength > 0) field.SelectedText = map(field.SelectedText);
        else field.Text = map(field.Text);
    });

    private void AddText(DocumentPane pane, string text) => EditField(pane, field =>
    {
        if (!field.IsReadOnly) field.SelectedText = text;
    });

    private void EditField(DocumentPane pane, Action<TextBox> edit)
    {
        if (previewInsertPoint?.Pane == pane && wordEditField is { } field) edit(field);
        else if (pane.WordFirstField is { } first) { first.Focus(FocusState.Programmatic); edit(first); }
    }

    private static string ListText(string text, bool ordered) => string.Join('\n', WithLf(text).Split('\n').Select((line, i) =>
        ordered ? $"{i + 1}.\u00a0{line}" : "• " + line));

    private void FindWord(DocumentPane pane, bool replace)
    {
        textFocus = pane;
        OpenFind(replace);
    }

    private void BreakWordPage(DocumentPane pane) => EditField(pane, _ => wordInsertPageBreak?.Invoke());

    private async Task InsertCoverAsync(DocumentPane pane)
    {
        var title = new TextBox { Header = "Título de la portada" };
        if (await ConfirmInsert("Insertar portada", title, () => !string.IsNullOrWhiteSpace(title.Text), title))
        {
            if (pane.WordFirstField is { IsReadOnly: false } first)
            {
                first.Focus(FocusState.Programmatic);
                first.Select(0, 0);
                first.SelectedText = $"{title.Text.Trim()}\n\n";
                wordInsertPageBreak?.Invoke();
            }
        }
    }

    private void UpdateWordOptions(Func<WordPageOptions, WordPageOptions> change) =>
        RunWordChange(() => document.UpdateWordPageOptions(WordRevision(), change(document.ReadWordPageOptions())), "Página actualizada.");

    private async Task EditWordPageTextAsync(string label, Func<WordPageOptions, string> read,
        Func<WordPageOptions, string, WordPageOptions> change)
    {
        if (externalLatex || showExample) return;
        var box = new TextBox { Header = label, Text = read(document.ReadWordPageOptions()), MaxLength = 240 };
        if (await ConfirmInsert(label, box)) UpdateWordOptions(options => change(options, box.Text.Trim()));
    }

    private void SetWordParallel(DocumentPane pane, bool parallel)
    {
        pane.WordParallel = parallel;
        pane.WordPages.Orientation = parallel ? Orientation.Horizontal : Orientation.Vertical;
        ReflowWord(pane);
    }

    private void ReflowWord(DocumentPane pane)
    {
        pane.WordStoryRevision = null;
        if (!externalLatex && pane.View == DocumentView.Word) RenderWordDocument(pane);
    }

    private void ApplyWordTheme(DocumentPane pane, WordDocumentTheme theme) => _ = RunWindowAction(async () =>
    {
        var source = ReferenceSource();
        var updated = document.ApplyDocumentTheme(WordRevision(), theme, source);
        if (source is not null && updated is not null) UpdateExternalDraft(source, updated, "Tema aplicado.");
        await AcademicChanged("Tema aplicado.", reuseThumbnails: true);
        ReflowWord(pane);
    });

    private async Task ReviewWordAsync(DocumentPane pane)
    {
        var session = document;
        var snapshot = session.Render(640);
        var result = await new WindowsSpellCheckerService().CheckAsync(snapshot.Text.Replace('\f', '\n'), pane.WordLanguage);
        if (closed || session != document) return;
        var rows = new StackPanel { Spacing = 6 };
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Ortografía", CloseButtonText = "Cerrar",
            Content = new ScrollViewer { MaxHeight = 370, Content = rows },
        };
        foreach (var issue in result.Take(30))
        {
            rows.Children.Add(new TextBlock { Text = snapshot.Text.Substring(issue.Start, issue.Length) });
            var choices = issue.Suggestions.Select(value => (value, (Action)(() => Replace(issue, value)))).ToArray();
            if (choices.Length > 0) rows.Children.Add(Choices("Sugerencias", choices));
        }
        if (result.Count == 0) rows.Children.Add(new TextBlock { Text = "Sin errores ortográficos." });
        await dialog.ShowAsync();

        void Replace(WordSpellingIssue issue, string replacement)
        {
            if (closed || session != document || session.Render(640).Revision != snapshot.Revision) return;
            var start = (uint)Encoding.UTF8.GetByteCount(snapshot.Text.AsSpan(0, issue.Start));
            var end = start + (uint)Encoding.UTF8.GetByteCount(snapshot.Text.AsSpan(issue.Start, issue.Length));
            var edited = session.UpdatePdfText(new PdfTextSelection(snapshot.Revision, start, end,
                snapshot.Text.Substring(issue.Start, issue.Length)), replacement);
            UpdateEditors(edited.Text);
            MarkProjectChanged();
            RefreshPanelsAfterEdit();
            dialog.Hide();
        }
    }
}
