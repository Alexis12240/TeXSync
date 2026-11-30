using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private bool figuresExpanded = true;

    private void RenderProjectFiles()
    {
        NavigationBody.Children.Add(Label(showExample ? "Tesis de demostración" : workingTitle, 12, ink, bold: true));
        NavigationBody.Children.Add(ExplorerItem("documento.tex", null, (_, _) => OpenSource()));

        if (showExample)
        {
            NavigationBody.Children.Add(ExplorerItem("respuesta_pid.svg", "\uEB9F",
                (_, _) => PreviewFigure("respuesta_pid.svg", FigureCaption, ExamplePlot(1))));
            return;
        }

        var figures = new StackPanel { Spacing = 2 };
        for (var index = 0; index < academicElements.Count; index++)
        {
            if (academicElements[index] is not AcademicElement.Figure { LatexPath.Length: > 0 } figure)
            {
                continue;
            }
            var asset = index;
            var fileName = figure.LatexPath[(figure.LatexPath.LastIndexOf('/') + 1)..];
            var row = ExplorerItem(fileName, "\uEB9F", (_, _) =>
            {
                var preview = thumbnails.TryGetValue(asset, out var thumbnail)
                    ? (UIElement)new Image
                    {
                        Source = thumbnail, MaxWidth = 540, MaxHeight = 410,
                        Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                    }
                    : Label("Vista previa no disponible.", 12, muted);
                PreviewFigure(fileName, figure.Caption, preview, figure.LatexPath);
            });
            ToolTipService.SetToolTip(row, figure.LatexPath);
            figures.Children.Add(row);
        }
        if (figures.Children.Count > 0)
        {
            var folder = new Expander
            {
                Header = ExplorerLabel("figuras", "\uE8B7"),
                Content = figures,
                IsExpanded = figuresExpanded,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            folder.Expanding += (_, _) => figuresExpanded = true;
            folder.Collapsed += (_, _) => figuresExpanded = false;
            NavigationBody.Children.Add(folder);
        }
    }

    private void RenderProjectOutline(StackPanel body)
    {
        if (academicElements.Count == 0)
        {
            body.Children.Add(Label("Aquí aparecerán las figuras, ecuaciones y citas.", 12, muted));
        }
        foreach (var (element, index) in academicElements.Select((item, index) => (item, index)).OrderBy(pair => pair.item.TextPosition))
        {
            var (title, detail) = ElementDescription(element);
            var glyph = element is AcademicElement.Figure ? "\uEB9F" : element is AcademicElement.Citation ? "\uE8F1" : "∑";
            var label = string.IsNullOrWhiteSpace(detail) ? title : $"{title} · {detail}";
            var row = ExplorerItem(label, glyph, (_, _) => GoToOutlineElement(index));
            ToolTipService.SetToolTip(row, label);
            body.Children.Add(row);
        }
    }

    private Button ExplorerItem(string title, string? glyph, RoutedEventHandler invoke)
    {
        var button = QuietAction(title);
        button.Content = ExplorerLabel(title, glyph);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
        button.Click += invoke;
        return button;
    }

    private Grid ExplorerLabel(string title, string? glyph)
    {
        var row = new Grid { ColumnSpacing = 7 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        IconElement icon = glyph is null
            ? new ImageIcon
            {
                Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/Formats/png/format-tex-24.png")),
                Width = 16, Height = 16,
            }
            : new FontIcon { Glyph = glyph, FontSize = 13, Foreground = accent,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(glyph == "∑" ? "Segoe UI" : "Segoe Fluent Icons") };
        row.Children.Add(icon);
        var label = new TextBlock
        {
            Text = title, FontSize = 12, Foreground = ink,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        return row;
    }

    private void OpenSource(string? path = null)
    {
        LeftPane.CodeTargetPath = path;
        SetViews(DocumentView.Latex, RightPane.View);
        if (layout == LayoutMode.Right)
        {
            ApplyLayout(LayoutMode.Split);
        }
    }

    private void GoToOutlineElement(int index)
    {
        SetViews(DocumentView.Visual, RightPane.View);
        if (layout == LayoutMode.Right)
        {
            ApplyLayout(LayoutMode.Split);
        }
        var elements = document.ReadAcademicElements();
        if (index < 0 || index >= elements.Count)
        {
            return;
        }
        var element = elements[index];
        var text = Encoding.UTF8.GetBytes(WithLf(LeftPane.Editor.Text));
        var byteOffset = (int)Math.Min(element.TextPosition, (uint)text.Length);
        var offset = Encoding.UTF8.GetCharCount(text.AsSpan(0, byteOffset));
        LeftPane.Editor.Focus(FocusState.Programmatic);
        LeftPane.Editor.Select(offset, 0);
    }

    private async void PreviewFigure(string fileName, string caption, UIElement preview, string? path = null)
    {
        await RunFileOperation(async () =>
        {
            var body = new StackPanel { Spacing = 9 };
            body.Children.Add(preview);
            if (caption.Length > 0)
            {
                body.Children.Add(Label(caption, 12, muted));
            }
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
                Title = fileName,
                Content = body,
                PrimaryButtonText = path is null ? "" : "Ver en el código",
                CloseButtonText = "Cerrar",
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            {
                OpenSource(path);
            }
        });
    }
}
