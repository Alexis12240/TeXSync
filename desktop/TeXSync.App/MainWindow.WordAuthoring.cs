// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.App.Controls;
using TeXSync.App.Views;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private void AddWordAuthoringCommands(DocumentPane pane)
    {
        var ribbon = pane.WordToolbar;
        ribbon.AddGroup(WordRibbonTab.Home, "Formato",
            Command("Negrita", () => FormatWord(pane, "Bold", toggle: true)),
            Command("Cursiva", () => FormatWord(pane, "Italic", toggle: true)),
            Command("Subrayar", () => FormatWord(pane, "Underline", toggle: true)),
            Choices("Efectos", ("Tachado", () => FormatWord(pane, "Strike", toggle: true)),
                ("Subíndice", () => FormatWord(pane, "Subscript", toggle: true)),
                ("Superíndice", () => FormatWord(pane, "Superscript", toggle: true)),
                ("Resaltar", () => FormatWord(pane, "Highlight", toggle: true)),
                ("Borrar formato", () => FormatWord(pane, "", toggle: true))));
        ribbon.AddGroup(WordRibbonTab.Design, "Tipografía",
            Choices("Familia", ("Serif", () => FormatWord(pane, "Font", "Serif")),
                ("Sans", () => FormatWord(pane, "Font", "Sans")), ("Monoespaciada", () => FormatWord(pane, "Font", "Monospace"))),
            Choices("Color de texto", ("Azul", () => FormatWord(pane, "Color", "274D86")),
                ("Rojo", () => FormatWord(pane, "Color", "A63136")), ("Predeterminado", () => FormatWord(pane, "Color", toggle: true))),
            Choices("Interlineado", ("Sencillo", () => FormatWord(pane, "Spacing", "1", paragraph: true)),
                ("1,5", () => FormatWord(pane, "Spacing", "1.5", paragraph: true)),
                ("Doble", () => FormatWord(pane, "Spacing", "2", paragraph: true))));
        ribbon.AddGroup(WordRibbonTab.Insert, "Objetos de texto y gráficos",
            Command("Vínculo", () => _ = RunWindowAction(() => PromptWordValue(pane, "Vínculo", "URL (https://)", "Link"))),
            Command("Cuadro de texto", () => _ = RunWindowAction(() => PromptWordValue(pane, "Cuadro de texto", "Texto", "TextBox"))),
            Command("PGFPlots", () => _ = RunWindowAction(() => PromptWordValue(pane, "Gráfico PGFPlots", "Puntos x,y separados por ;", "Plot"))));
        ribbon.AddGroup(WordRibbonTab.References, "Índice y notas",
            Command("Tabla de contenido", () => InsertWordField(pane, "Contents")),
            Command("Lista de figuras", () => InsertWordField(pane, "ListOfFigures")),
            Command("Nota al pie", () => _ = RunWindowAction(() => PromptWordValue(pane, "Nota al pie", "Texto", "Footnote"))),
            Command("Nota al final", () => _ = RunWindowAction(() => PromptWordValue(pane, "Nota al final", "Texto", "Endnote"))),
            Command("Marcar entrada", () => _ = RunWindowAction(() => PromptWordValue(pane, "Entrada del índice", "Término", "IndexEntry"))),
            Command("Insertar índice", () => InsertWordField(pane, "PrintIndex")),
            Command("Marcador", () => _ = RunWindowAction(() => PromptWordValue(pane, "Marcador", "Clave", "Bookmark"))),
            Command("Referencia cruzada", () => _ = RunWindowAction(() => PromptWordValue(pane, "Referencia cruzada", "Clave del marcador", "CrossReference"))));
        ribbon.AddGroup(WordRibbonTab.Review, "Control de cambios",
            Choices("Seguimiento", ("Iniciar", () => Track("Start", "Control de cambios activado.")),
                ("Detener", () => Track("Stop", "Control de cambios desactivado.")),
                ("Ver cambios", () => _ = RunWindowAction(() => CompareWordAsync(false))),
                ("Aceptar cambios de texto", () => Track("Accept", "Cambios de texto aceptados.")),
                ("Rechazar cambios de texto", () => Track("Reject", "Cambios de texto rechazados."))),
            Command("Comparar con DOCX", () => _ = RunWindowAction(() => CompareWordAsync(true))));
        ribbon.AddGroup(WordRibbonTab.Table, "Combinación",
            Command("Combinar con la derecha", () => MergeWordTable(pane, 2)),
            Command("Dividir celda", () => MergeWordTable(pane, 0)));

        void Track(string action, string status) => RunWordChange(() =>
        {
            var body = document.TrackText(WordRevision(), action);
            if (action == "Reject") UpdateEditors(body);
        }, status);
    }

    private void FormatWord(DocumentPane pane, string kind, string value = "", bool toggle = false, bool paragraph = false)
    {
        EditField(pane, field =>
        {
            if (field.IsReadOnly || field.Tag is not WordRange range) return;
            var start = field.SelectionStart;
            var end = start + field.SelectionLength;
            if (paragraph || start == end)
            {
                while (start > 0 && field.Text[start - 1] is not ('\r' or '\n')) start--;
                while (end < field.Text.Length && field.Text[end] is not ('\r' or '\n')) end++;
            }
            if (start == end) return;
            var left = range.Start + (uint)Encoding.UTF8.GetByteCount(WithLf(field.Text[..start]));
            var right = range.Start + (uint)Encoding.UTF8.GetByteCount(WithLf(field.Text[..end]));
            var remove = toggle && (kind.Length == 0 || document.ReadWordAuthoring().Marks
                .Any(mark => mark.Kind == kind && mark.Start <= left && mark.End >= right));
            if (toggle && !remove && kind == "Color") return;
            RunWordChange(() => document.FormatText(WordRevision(), left, right, kind, value, remove), "Formato actualizado.");
        });
    }

    private async Task PromptWordValue(DocumentPane pane, string title, string header, string kind)
    {
        var input = new TextBox { Header = header, MaxLength = 1500 };
        if (!await ConfirmInsert(title, input, () => !string.IsNullOrWhiteSpace(input.Text), input)) return;
        if (kind == "Link") FormatWord(pane, kind, input.Text.Trim());
        else InsertWordField(pane, kind, input.Text.Trim());
    }

    private void InsertWordField(DocumentPane pane, string kind, string value = "") =>
        RunWordChange(() => document.InsertField(WordRevision(), WordInsertPosition(pane), kind, value), "Elemento insertado.");

    private void MergeWordTable(DocumentPane pane, uint columns)
    {
        if (pane.WordSelectedTable is not int asset) return;
        var (row, column) = pane.WordSelectedCell;
        RunWordChange(() => document.MergeCells(WordRevision(), (uint)asset, (uint)row, (uint)column, columns),
            columns == 0 ? "Celda dividida." : "Celdas combinadas.");
    }

    private async Task CompareWordAsync(bool file)
    {
        if (externalLatex || showExample) return;
        string? path = null;
        if (file)
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".docx");
            if (await picker.PickSingleFileAsync() is not { } result) return;
            path = result.Path;
        }
        else if (!document.ReadWordAuthoring().Tracking)
        {
            FileStatus.Text = "Activa el control de cambios para registrar una versión de referencia.";
            return;
        }
        var (start, before, after) = document.CompareText(path);
        var rows = new StackPanel { Spacing = 10 };
        if (before == after) rows.Children.Add(new TextBlock { Text = "El texto coincide." });
        else
        {
            var body = document.Render(640).Text;
            var prefix = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(body).AsSpan(0, (int)start));
            rows.Children.Add(new TextBlock { Text = $"Desde la línea {prefix.Count(ch => ch == '\n') + 1}" });
            rows.Children.Add(new TextBox { Header = "Texto anterior", Text = before, IsReadOnly = true, TextWrapping = TextWrapping.Wrap });
            rows.Children.Add(new TextBox { Header = "Texto actual", Text = after, IsReadOnly = true, TextWrapping = TextWrapping.Wrap });
        }
        await new ContentDialog { XamlRoot = Root.XamlRoot, Title = file ? "Comparar documentos" : "Cambios de texto",
            CloseButtonText = "Cerrar", Content = new ScrollViewer { MaxHeight = 450, Content = rows } }.ShowAsync();
    }

    private TextBlock WordFormattedText(byte[] text, uint start, uint end, WordTextMark[] marks)
    {
        var label = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = paperInk,
            FontFamily = new FontFamily(writingFont), FontSize = 16, Padding = new Thickness(0, 0, 0, 3),
        };
        var boundaries = marks.SelectMany(m => new[] { Math.Max(start, m.Start), Math.Min(end, m.End) })
            .Append(start).Append(end).Distinct().Order().ToArray();
        for (var i = 0; i + 1 < boundaries.Length; i++)
        {
            var at = boundaries[i];
            var run = new Run { Text = Encoding.UTF8.GetString(text.AsSpan((int)at, (int)(boundaries[i + 1] - at))) };
            foreach (var mark in marks.Where(mark => mark.Start <= at && mark.End > at))
            {
                switch (mark.Kind)
                {
                    case "Bold": run.FontWeight = FontWeights.Bold; break;
                    case "Italic": run.FontStyle = Windows.UI.Text.FontStyle.Italic; break;
                    case "Underline": case "Link": run.TextDecorations |= Windows.UI.Text.TextDecorations.Underline; break;
                    case "Strike": run.TextDecorations |= Windows.UI.Text.TextDecorations.Strikethrough; break;
                    case "Size": run.FontSize = double.Parse(mark.Value, CultureInfo.InvariantCulture); break;
                    case "Heading":
                        run.FontWeight = FontWeights.SemiBold;
                        run.FontSize = mark.Value switch { "title" => 30, "1" => 24, "subtitle" => 21, _ => 20 };
                        break;
                    case "Subscript": case "Superscript": run.FontSize = 11; break;
                    case "Font": run.FontFamily = new FontFamily(mark.Value switch
                        { "Serif" => "Cambria", "Monospace" => "Consolas", _ => "Segoe UI" }); break;
                    case "Color":
                        var color = Convert.ToUInt32(mark.Value, 16);
                        run.Foreground = Brush((byte)(color >> 16), (byte)(color >> 8), (byte)color);
                        break;
                    case "Highlight":
                        label.TextHighlighters.Add(new TextHighlighter { Background = Brush(248, 214, 101), Foreground = Brush(45, 39, 20),
                            Ranges = { new TextRange { StartIndex = Encoding.UTF8.GetCharCount(text.AsSpan((int)start, (int)(at - start))),
                                Length = run.Text.Length } } });
                        break;
                    case "Alignment":
                        label.TextAlignment = Enum.Parse<TextAlignment>(mark.Value);
                        break;
                    case "Spacing":
                        label.LineHeight = 19 * double.Parse(mark.Value, CultureInfo.InvariantCulture);
                        break;
                }
            }
            label.Inlines.Add(run);
        }
        return label;
    }

    private UIElement WordFieldView(WordDocumentField field, WordAuthoringState authoring, byte[] body)
    {
        if (field.Kind == "Plot") return WordPlotView(field.Value);
        if (field.Kind is "Contents" or "ListOfFigures" or "PrintIndex")
        {
            var entries = field.Kind switch
            {
                "Contents" => authoring.Marks.Where(mark => mark.Kind == "Heading").OrderBy(mark => mark.Start)
                    .Select(mark => Encoding.UTF8.GetString(body.AsSpan((int)mark.Start, (int)(mark.End - mark.Start)))),
                "ListOfFigures" => academicElements.OfType<AcademicElement.Figure>().Where(figure => figure.Visual.Caption)
                    .Select((figure, index) => $"Figura {index + 1} · {figure.Caption}"),
                _ => authoring.Fields.Where(item => item.Kind == "IndexEntry").Select(item => item.Value).Distinct().Order(),
            };
            var guide = new StackPanel { Spacing = 3 };
            guide.Children.Add(Label(field.Kind switch { "Contents" => "Tabla de contenido",
                "ListOfFigures" => "Lista de figuras", _ => "Índice" }, 15, paperInk, bold: true));
            foreach (var entry in entries) guide.Children.Add(Label(entry, 12, paperMuted));
            return guide;
        }

        var text = field.Kind switch
        {
            "IndexEntry" => "Entrada del índice · " + field.Value,
            "Footnote" => "Nota al pie · " + field.Value,
            "Endnote" => "Nota al final · " + field.Value,
            "Bookmark" => "Marcador · " + field.Value,
            "CrossReference" => "Referencia · " + field.Value,
            _ => field.Value,
        };
        return Label(text, 12, paperMuted, bold: true);
    }
    private CanvasControl WordPlotView(string value)
    {
        var points = value.Split(';').Select(point => point.Split(',')).Select(axis =>
            (X: double.Parse(axis[0], CultureInfo.InvariantCulture), Y: double.Parse(axis[1], CultureInfo.InvariantCulture))).ToArray();
        var minX = points.Min(point => point.X);
        var minY = points.Min(point => point.Y);
        var rangeX = points.Max(point => point.X) - minX;
        var rangeY = points.Max(point => point.Y) - minY;
        var canvas = new CanvasControl { Height = 150 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(canvas, "Gráfico PGFPlots");
        canvas.Draw += (sender, args) =>
        {
            var width = (float)sender.ActualWidth - 48;
            var height = (float)sender.ActualHeight - 38;
            if (width <= 0 || height <= 0) return;
            var drawing = args.DrawingSession;
            var ink = paperInk.Color;
            var accent = Windows.UI.Color.FromArgb(255, 47, 115, 180);
            drawing.DrawLine(30, 10, 30, height + 10, ink);
            drawing.DrawLine(30, height + 10, width + 30, height + 10, ink);
            drawing.DrawText("x", width + 25, height + 11, ink);
            drawing.DrawText("y", 14, 2, ink);
            System.Numerics.Vector2? previous = null;
            foreach (var (x, y) in points)
            {
                var current = new System.Numerics.Vector2(30 + (float)(rangeX > 0 ? (x - minX) / rangeX : .5) * width,
                    10 + (float)(rangeY > 0 ? (1 - (y - minY) / rangeY) : .5) * height);
                if (previous is { } from) drawing.DrawLine(from, current, accent, 2);
                drawing.FillCircle(current, 3, accent);
                previous = current;
            }
        };
        canvas.Unloaded += (_, _) => canvas.RemoveFromVisualTree();
        return canvas;
    }

}
