using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private IReadOnlyList<AcademicElement> academicElements = [];
    private readonly SolidColorBrush paperInk = Brush(24, 24, 27);
    private readonly SolidColorBrush paperMuted = Brush(82, 82, 91);
    private readonly SolidColorBrush paperAccent = Brush(30, 64, 175);
    private readonly Dictionary<int, ImageSource> thumbnails = [];

    private void ResizeCards(DocumentPane pane)
    {
        var width = pane.CardsView.ActualWidth;
        if (width > 0)
        {
            pane.Cards.Width = Math.Max(220, width - 17);
        }
    }

    private void RenderCards(DocumentPane pane)
    {
        ResizeCards(pane);
        pane.Cards.Children.Clear();
        const double scale = 1;
        var mode = pane.View;
        if (mode == DocumentView.Visual)
        {
            for (var index = 0; index < exampleBlocks.Length; index++)
            {
                pane.Cards.Children.Add(ExampleBlockCard(index, scale));
            }
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var label in new[] { "+ Nueva sección", "+ Figura", "+ Ecuación" })
            {
                var action = QuietAction(label);
                action.Click += (_, _) => FileStatus.Text = "Crea un documento para añadir contenido.";
                actions.Children.Add(action);
            }
            pane.Cards.Children.Add(actions);
            return;
        }

        var word = mode == DocumentView.Word;
        var color = word ? Brush(30, 64, 175) : Brush(15, 118, 110);
        var badge = word ? "Documento Word (.docx)" : "Vista PDF (.pdf)";
        var badgeContent = Label($"{badge} · {(showExample ? "Ejemplo" : "Contenido del documento")}", 11.5, color);
        badgeContent.TextAlignment = TextAlignment.Center;
        var badgeFrame = Frame(badgeContent, word ? Brush(219, 234, 254) : Brush(204, 251, 241),
            new Thickness(10, 4, 10, 4), border: false);
        badgeFrame.HorizontalAlignment = HorizontalAlignment.Center;
        badgeFrame.CornerRadius = new CornerRadius(15);
        pane.Cards.Children.Add(badgeFrame);

        var page = new StackPanel { Spacing = 14 * scale };
        var title = Label(DocumentTitle.Text, 22 * scale, paperInk, bold: true, serif: !word);
        title.TextAlignment = TextAlignment.Center;
        page.Children.Add(title);
        var subtitle = Label(word ? "Vista de documento Word (.docx)" : "Vista de documento PDF", 11.5 * scale, paperMuted);
        subtitle.TextAlignment = TextAlignment.Center;
        page.Children.Add(subtitle);
        page.Children.Add(Rule());
        if (showExample)
        {
            for (var index = 0; index < exampleBlocks.Length; index++)
            {
                page.Children.Add(ExampleBlockCard(index, scale, onPaper: true, serif: !word));
            }
            page.Children.Add(Rule());
            page.Children.Add(Label("Referencias", 13 * scale, paperInk, bold: true, serif: !word));
            for (var index = 0; index < exampleAuthors.Length; index++)
            {
                page.Children.Add(Label($"[{index + 1}] {exampleAuthors[index]}. {exampleTitles[index].TrimEnd('.')}.",
                    11.5 * scale, paperInk, serif: !word));
            }
        }
        else
        {
            var original = document.Render(640).Text;
            var text = Label(original.Length == 0 ? "Haz clic para escribir" : original, 14 * scale, paperInk);
            text.MinHeight = 28;
            page.Children.Add(text);
            text.Tapped += (_, _) =>
            {
                if (finishPreviewEdit is not null || !CanStartPreviewEdit())
                {
                    return;
                }
                var index = page.Children.IndexOf(text);
                var field = PreviewTextField(original, 14 * scale, "Texto de Word");
                StartPreviewEdit(pane, field, original, () => page.Children[index] = text, value =>
                {
                    document.SetText(value);
                    return value;
                }, original.Length);
                page.Children[index] = field;
            };
            for (var index = 0; index < academicElements.Count; index++)
            {
                page.Children.Add(AcademicCard(index, scale, allowRemove: false));
            }
        }
        var paper = Frame(page, paperBackground, new Thickness(29 * scale, 32 * scale, 29 * scale, 32 * scale));
        paper.CornerRadius = new CornerRadius(4);
        paper.MaxWidth = 640 * scale;
        paper.MinHeight = 420 * scale;
        pane.Cards.Children.Add(paper);
    }

    private Border ExampleBlockCard(int index, double scale, bool onPaper = false, bool serif = false)
    {
        var block = new StackPanel { Spacing = 6 * scale };
        if (index < 2)
        {
            block.Children.Add(Label(exampleBlocks[index], (onPaper ? 15 : 16) * scale, paperInk, bold: true, serif: serif));
            block.Children.Add(Label(index == 0 ? Introduction : Theory, 13 * scale, paperInk, serif: serif));
        }
        else if (index == 2)
        {
            if (!onPaper)
            {
                block.Children.Add(Label("Figura interactiva · 85%", 12 * scale, paperMuted));
            }
            block.Children.Add(ExamplePlot(scale));
            var caption = Label(FigureCaption, 11.5 * scale, paperMuted, serif: serif);
            caption.TextAlignment = TextAlignment.Center;
            block.Children.Add(caption);
        }
        else
        {
            if (!onPaper)
            {
                block.Children.Add(Label("Ecuación", 12 * scale, paperMuted));
            }
            var equation = Label(EquationLabel, 14 * scale, paperInk, serif: true);
            equation.TextAlignment = TextAlignment.Center;
            block.Children.Add(equation);
        }
        var selected = selectedBlock == index;
        var card = Frame(block, selected && (!darkTheme || keepWhitePaper) ? Brush(247, 249, 255) : paperBackground,
            new Thickness(onPaper ? 6 : 13), border: selected || !onPaper || index == 3);
        if (selected)
        {
            card.BorderBrush = accent;
            card.BorderThickness = new Thickness(1.5);
        }
        card.Tapped += (_, _) => SelectExampleBlock(index);
        return card;
    }

    private Border AcademicCard(int index, double scale, bool allowRemove, bool showHeading = true, DocumentPane? editingPane = null)
    {
        var element = academicElements[index];
        var (title, description) = ElementDescription(element);
        var wordTable = element is AcademicElement.Table && editingPane?.View == DocumentView.Word
            ? document.ReadWordAuthoring() : null;
        var appearance = wordTable?.Tables.FirstOrDefault(item => item.Asset == (uint)index);
        var body = new StackPanel { Spacing = 5 };
        if (showHeading)
        {
            body.Children.Add(Label(title, 12 * scale, paperMuted, bold: true));
        }
        if (element is AcademicElement.Figure figure && thumbnails.TryGetValue(index, out var source))
        {
            var alignment = figure.Alignment switch
            {
                FigurePosition.Left => HorizontalAlignment.Left,
                FigurePosition.Right => HorizontalAlignment.Right,
                _ => HorizontalAlignment.Center,
            };
            body.Children.Add(new Image { Source = source, MaxWidth = 240 * scale, MaxHeight = 130 * scale,
                HorizontalAlignment = alignment });
        }
        if (element is AcademicElement.Table table && table.Rows is [var firstRow, ..])
        {
            var grid = new Grid();
            var spans = wordTable?.Spans.Where(span => span.Asset == (uint)index).ToArray() ?? [];
            foreach (var _ in firstRow)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition());
            }
            for (var row = 0; row < table.Rows.Count; row++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (var column = 0; column < table.Rows[row].Count; column++)
                {
                    var text = table.Rows[row][column];
                    var span = spans.FirstOrDefault(item => item.Row == row && item.Column == column);
                    var width = (int)(span?.Columns ?? 1);
                    var display = width == 1 ? text : string.Join(" ", table.Rows[row].Skip(column).Take(width).Where(value => value.Length > 0));
                    var header = row == 0 && appearance?.Style == WordTableStyle.Header;
                    var tinted = header || appearance?.Style == WordTableStyle.Banded && row % 2 == 1;
                    var label = Label(display, 12 * scale, paperInk, bold: header, serif: true);
                    var cell = new Border { BorderBrush = paperBorder,
                        BorderThickness = appearance?.Style == WordTableStyle.Borderless ? new Thickness(0) : new Thickness(0, 0, 1, 1),
                        Padding = new Thickness(5), Background = tinted
                            ? (paperBackground.Color.R < 128 ? Brush(49, 60, 77) : Brush(226, 235, 247)) : paperBackground, Child = label };
                    if (editingPane is not null)
                    {
                        var rowIndex = (uint)row;
                        var columnIndex = (uint)column;
                        cell.Tapped += (_, args) =>
                        {
                            if (finishPreviewEdit is not null || !CanStartPreviewEdit())
                            {
                                return;
                            }
                            args.Handled = true;
                            if (editingPane.View == DocumentView.Word)
                                editingPane.WordSelectedCell = ((int)rowIndex, (int)columnIndex);
                            var input = PreviewTextField(text, 12 * scale, "Celda de tabla");
                            EditTableCell(editingPane, input, document.Render(640).Revision, (uint)index, rowIndex, columnIndex, text,
                                () => cell.Child = label);
                            cell.Child = input;
                        };
                    }
                    Grid.SetRow(cell, row);
                    Grid.SetColumn(cell, column);
                    Grid.SetColumnSpan(cell, width);
                    grid.Children.Add(cell);
                    column += width - 1;
                }
            }
            body.Children.Add(grid);
        }
        else if (element.MathDisplay is { } equation)
        {
            var canvas = new Canvas
            {
                Width = Math.Max(1, equation.Width * scale),
                Height = Math.Max(1, (equation.Ascent + equation.Descent + 4) * scale),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            foreach (var run in equation.Runs)
            {
                var text = Label(run.Text, run.FontSize * scale, paperInk, serif: true);
                text.TextWrapping = TextWrapping.NoWrap;
                Canvas.SetLeft(text, run.X * scale);
                Canvas.SetTop(text, (equation.Ascent + run.Baseline - run.FontSize * 0.95) * scale);
                canvas.Children.Add(text);
            }
            body.Children.Add(canvas);
        }
        else if (element is AcademicElement.Fraction fraction)
        {
            var fractionBody = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
            var numerator = Label(fraction.Numerator, 14 * scale, paperInk, serif: true);
            numerator.TextAlignment = TextAlignment.Center;
            var denominator = Label(fraction.Denominator, 14 * scale, paperInk, serif: true);
            denominator.TextAlignment = TextAlignment.Center;
            fractionBody.Children.Add(numerator);
            fractionBody.Children.Add(new Border { Background = paperInk, Height = 1 });
            fractionBody.Children.Add(denominator);
            body.Children.Add(fractionBody);
        }
        else
        {
            body.Children.Add(Label(description, 13 * scale, paperInk, serif: element is not AcademicElement.Citation));
        }
        if (allowRemove)
        {
            var remove = QuietAction("Quitar");
            remove.Click += (_, _) => _ = RunFileOperation(async () =>
            {
                document.RemoveAcademicElement(index);
                await AcademicChanged("Elemento quitado.");
            });
            body.Children.Add(remove);
        }
        var card = Frame(body, paperBackground, new Thickness(9));
        if (wordTable is not null && editingPane is { } wordPane)
        {
            var available = Math.Max(80, WordPageWidth(wordPane) - 2 * WordMarginDip(wordPane));
            card.HorizontalAlignment = HorizontalAlignment.Left;
            card.Width = available * (appearance?.WidthPercent ?? 100) / 100;
            if (wordPane.WordReadMode) return card;
            var grip = new Microsoft.UI.Xaml.Controls.Primitives.Thumb
            {
                Width = 20, Height = 12, HorizontalAlignment = HorizontalAlignment.Right, Background = paperAccent,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grip, "Cambiar ancho de tabla");
            ToolTipService.SetToolTip(grip, "Arrastra para cambiar el ancho de la tabla");
            grip.DragDelta += (_, args) => card.Width = Math.Clamp(card.Width + args.HorizontalChange, available * .25, available);
            grip.DragCompleted += (_, args) =>
            {
                if (!args.Canceled) SetWordTableLook(wordPane, (byte)Math.Round(card.Width / available * 100), table: index);
                else card.Width = available * (appearance?.WidthPercent ?? 100) / 100;
            };
            body.Children.Add(grip);
        }
        return card;
    }

    private static (string Title, string Description) ElementDescription(AcademicElement element) => element switch
    {
        AcademicElement.Figure figure => ("Figura", figure.Caption),
        AcademicElement.Equation equation => ("Ecuación", equation.Expression),
        AcademicElement.Fraction fraction => ("Fracción", $"({fraction.Numerator}) / ({fraction.Denominator})"),
        AcademicElement.SquareRoot root => ("Raíz", $"√({root.Radicand})"),
        AcademicElement.Table table => ("Tabla", $"{table.Rows.Count} filas · {table.Rows.FirstOrDefault()?.Count ?? 0} columnas"),
        AcademicElement.Citation citation => ("Cita", string.Join(" · ",
            new[] { $"{citation.Author} ({citation.Year})", citation.Title, citation.Publication, citation.Identifier }
                .Where(part => part.Length > 0))),
        _ => throw new InvalidOperationException("Elemento desconocido."),
    };

    private static TextBlock Label(string text, double size, Brush foreground, bool bold = false, bool serif = false) => new()
    {
        Text = text, FontSize = size, Foreground = foreground, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        FontFamily = new FontFamily(serif ? "Georgia" : "Segoe UI"),
    };

    private Border Frame(UIElement content, Brush background, Thickness padding, bool border = true) => new()
    {
        Child = content, Background = background, BorderBrush = hairline, BorderThickness = new Thickness(border ? 1 : 0),
        CornerRadius = new CornerRadius(7), Padding = padding,
    };

    private Border Rule() => new() { Background = hairline, Height = 1 };

    private Button QuietAction(string text) => new()
    {
        Content = text, FontSize = 12, Foreground = muted, Background = transparent, BorderThickness = new Thickness(0),
        HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 24, Padding = new Thickness(6, 3, 6, 3),
    };
}
