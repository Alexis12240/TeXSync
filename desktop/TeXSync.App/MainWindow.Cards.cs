using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private IReadOnlyList<AcademicElement> academicElements = [];
    private readonly Dictionary<int, ImageSource> thumbnails = [];

    private void ResizeCards(DocumentPane pane)
    {
        var width = pane.CardsView.ActualWidth;
        if (width > 0)
        {
            pane.Cards.Width = Math.Max(220, width - 17) * Math.Max(1, zoom / 100.0);
        }
    }

    private void RenderCards(DocumentPane pane)
    {
        ResizeCards(pane);
        pane.Cards.Children.Clear();
        var scale = zoom / 100.0;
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

        var slate = mode == DocumentView.PowerPoint;
        var word = mode == DocumentView.Word;
        var color = slate ? Brush(180, 83, 9) : word ? accent : Brush(15, 118, 110);
        var badge = slate ? "Presentación PowerPoint (.pptx)" : word ? "Documento Microsoft Word (.docx)" : "Vista PDF Tipográfica (.pdf)";
        var badgeContent = Label($"{badge} · {(showExample ? "Ejemplo" : "Vista conceptual")}", 11.5, color);
        badgeContent.TextAlignment = TextAlignment.Center;
        var badgeFrame = Frame(badgeContent, slate ? Brush(254, 243, 199) : word ? Brush(219, 234, 254) : Brush(204, 251, 241),
            new Thickness(10, 4, 10, 4), border: false);
        badgeFrame.HorizontalAlignment = HorizontalAlignment.Center;
        badgeFrame.CornerRadius = new CornerRadius(15);
        pane.Cards.Children.Add(badgeFrame);

        if (slate)
        {
            RenderSlides(pane, scale);
            return;
        }

        var page = new StackPanel { Spacing = 14 * scale };
        var title = Label(DocumentTitle.Text, 22 * scale, ink, bold: true, serif: !word);
        title.TextAlignment = TextAlignment.Center;
        page.Children.Add(title);
        var subtitle = Label(word ? "Vista de documento Word (.docx)" : "Vista de documento PDF", 11.5 * scale, muted);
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
            page.Children.Add(Label("Referencias", 13 * scale, ink, bold: true, serif: !word));
            for (var index = 0; index < exampleAuthors.Length; index++)
            {
                page.Children.Add(Label($"[{index + 1}] {exampleAuthors[index]}. {exampleTitles[index].TrimEnd('.')}.",
                    11.5 * scale, ink, serif: !word));
            }
        }
        else
        {
            page.Children.Add(Label(LeftPane.Editor.Text, 14 * scale, ink));
            for (var index = 0; index < academicElements.Count; index++)
            {
                page.Children.Add(AcademicCard(index, scale, allowRemove: false));
            }
        }
        var paper = Frame(page, white, new Thickness(29 * scale, 32 * scale, 29 * scale, 32 * scale));
        paper.CornerRadius = new CornerRadius(4);
        paper.MaxWidth = 640 * scale;
        paper.MinHeight = 420 * scale;
        pane.Cards.Children.Add(paper);
    }

    private void RenderSlides(DocumentPane pane, double scale)
    {
        var slideWidth = Math.Min(660 * scale, Math.Max(180, pane.CardsView.ActualWidth - 63) * scale);
        var groups = showExample ? 2 : 1;
        for (var slide = 0; slide < groups; slide++)
        {
            var content = new StackPanel { Spacing = 10 * scale };
            content.Children.Add(Label(DocumentTitle.Text, 12 * scale, Brush(180, 83, 9), bold: true));
            content.Children.Add(Rule());
            if (showExample)
            {
                var first = slide * 2;
                content.Children.Add(ExampleBlockCard(first, scale, onPaper: true));
                content.Children.Add(ExampleBlockCard(first + 1, scale, onPaper: true));
            }
            else
            {
                content.Children.Add(Label(LeftPane.Editor.Text, 15 * scale, ink));
            }
            var paper = Frame(content, white, new Thickness(18 * scale));
            paper.MinHeight = slideWidth * 9 / 16;
            paper.MaxWidth = 660 * scale;
            pane.Cards.Children.Add(paper);
        }
    }

    private Border ExampleBlockCard(int index, double scale, bool onPaper = false, bool serif = false)
    {
        var block = new StackPanel { Spacing = 6 * scale };
        if (index < 2)
        {
            block.Children.Add(Label(exampleBlocks[index], (onPaper ? 15 : 16) * scale, ink, bold: true, serif: serif));
            block.Children.Add(Label(index == 0 ? Introduction : Theory, 13 * scale, ink, serif: serif));
        }
        else if (index == 2)
        {
            if (!onPaper)
            {
                block.Children.Add(Label("Figura interactiva · 85%", 12 * scale, muted));
            }
            block.Children.Add(ExamplePlot(scale));
            var caption = Label(FigureCaption, 11.5 * scale, muted, serif: serif);
            caption.TextAlignment = TextAlignment.Center;
            block.Children.Add(caption);
        }
        else
        {
            if (!onPaper)
            {
                block.Children.Add(Label("Ecuación", 12 * scale, muted));
            }
            var equation = Label(EquationLabel, 14 * scale, ink, serif: true);
            equation.TextAlignment = TextAlignment.Center;
            block.Children.Add(equation);
        }
        var selected = selectedBlock == index;
        var card = Frame(block, selected ? Brush(247, 249, 255) : index == 3 ? Brush(250, 251, 253) : white,
            new Thickness(onPaper ? 6 : 13), border: selected || !onPaper || index == 3);
        if (selected)
        {
            card.BorderBrush = accent;
            card.BorderThickness = new Thickness(1.5);
        }
        card.Tapped += (_, _) => SelectExampleBlock(index);
        return card;
    }

    private Border AcademicCard(int index, double scale, bool allowRemove)
    {
        var element = academicElements[index];
        var (title, description) = ElementDescription(element);
        var body = new StackPanel { Spacing = 5 };
        body.Children.Add(Label(title, 12 * scale, muted, bold: true));
        if (thumbnails.TryGetValue(index, out var source))
        {
            body.Children.Add(new Image { Source = source, MaxWidth = 240 * scale, MaxHeight = 130 * scale });
        }
        body.Children.Add(Label(description, 13 * scale, ink, serif: element is not AcademicElement.Citation));
        if (allowRemove)
        {
            var remove = QuietAction("Quitar");
            remove.Click += async (_, _) => await RunFileOperation(async () =>
            {
                document.RemoveAcademicElement(index);
                await AcademicChanged("Elemento quitado.");
            });
            body.Children.Add(remove);
        }
        return Frame(body, chrome, new Thickness(9));
    }

    private static (string Title, string Description) ElementDescription(AcademicElement element) => element switch
    {
        AcademicElement.Figure figure => ("Figura", figure.Caption),
        AcademicElement.Equation equation => ("Ecuación", equation.Expression),
        AcademicElement.Fraction fraction => ("Fracción", $"({fraction.Numerator}) / ({fraction.Denominator})"),
        AcademicElement.SquareRoot root => ("Raíz", $"√({root.Radicand})"),
        AcademicElement.Citation citation => ("Cita", $"{citation.Author} ({citation.Year}) · {citation.Title}"),
        _ => throw new InvalidOperationException("Elemento desconocido."),
    };

    private static TextBlock Label(string text, double size, Brush foreground, bool bold = false, bool serif = false) => new()
    {
        Text = text, FontSize = size, Foreground = foreground, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        FontFamily = new FontFamily(serif ? "Georgia" : "Segoe UI"),
    };

    private static Border Frame(UIElement content, Brush background, Thickness padding, bool border = true) => new()
    {
        Child = content, Background = background, BorderBrush = hairline, BorderThickness = new Thickness(border ? 1 : 0),
        CornerRadius = new CornerRadius(7), Padding = padding,
    };

    private static Border Rule() => new() { Background = hairline, Height = 1 };

    private static Button QuietAction(string text) => new()
    {
        Content = text, FontSize = 12, Foreground = muted, Background = transparent, BorderThickness = new Thickness(0),
        HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 24, Padding = new Thickness(6, 3, 6, 3),
    };
}
