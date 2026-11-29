using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private const string ExampleTitle = "Tesis — Control Inteligente";
    private const string Introduction = "El control preciso de sistemas mecatrónicos exige documentar el modelado matemático y los resultados experimentales con claridad, manteniendo compatibilidad directa con Word, PowerPoint y PDF.";
    private const string Theory = "Un controlador PID calcula la señal de control a partir del error instantáneo, su integral acumulada y su tasa de cambio [1]. Así se estabiliza la respuesta transitoria sin depender de un modelo no lineal completo.";
    private const string FigureCaption = "Figura 2.1 — Respuesta al escalón con sintonización PID.";
    private const string EquationLabel = "u(t) = Kₚ · e(t) + Kᵢ · ∫ e(t) dt + Kd · de(t)/dt";
    private const string ExampleText = "1. Introducción " + Introduction + " 2. Marco Teórico " + Theory + " " + FigureCaption;

    private static readonly string[] exampleBlocks =
        ["1. Introducción", "2. Marco Teórico", "Figura 2.1", "Ecuación"];
    private static readonly string[] exampleAuthors = ["Åström & Murray (2021)", "Ogata (2010)"];
    private static readonly string[] exampleTitles =
        ["Feedback Systems: An Introduction for Scientists and Engineers", "Ingeniería de Control Moderna, 5ª ed."];

    private sealed record ExampleComment(string Author, string Anchor, string Body, bool Resolved = false);
    private readonly List<ExampleComment> exampleComments =
    [
        new("María", "Figura 2.1", "¿Agrandamos un poco la figura para que luzca mejor en Word?"),
        new("Asesor", "2. Marco Teórico", "Agrega la cita [2] al final de esta sección."),
    ];
    private int selectedBlock = 1;

    private void SetExample()
    {
        showExample = true;
        commentsOpen = true;
        UpdateSidebars();
        SetTitle(ExampleTitle);
        selectedBlock = 1;
        FileStatus.Text = "";
        SetViews(DocumentView.Latex, DocumentView.Word);
        ApplyLayout(LayoutMode.Split);
        SetNavigationTab(0);
        RefreshWorkspace();
    }

    private string ExampleLatex() => $$"""
        \documentclass[11pt,a4paper]{article}
        \title{ {{DocumentTitle.Text}} }
        \begin{document}
        \maketitle

        \section{1. Introducción}
        {{Introduction}}

        \section{2. Marco Teórico}
        {{Theory}}

        \begin{figure}[h]
          \centering
          \includegraphics[width=0.85\linewidth]{respuesta_pid.svg}
          \caption{ {{FigureCaption}} }
        \end{figure}

        \begin{equation}
          u(t) = K_p e(t) + K_i \int e(t)\,dt + K_d \frac{de(t)}{dt}
        \end{equation}

        \end{document}
        """;

    private void SelectExampleBlock(int index)
    {
        selectedBlock = index;
        foreach (var pane in panes)
        {
            if (pane.CardsView.Visibility == Visibility.Visible)
            {
                RenderCards(pane);
            }
            if (pane.SlidesView.Visibility == Visibility.Visible)
            {
                RenderSlide(pane);
            }
        }
        RenderNavigation();
        RenderComments();
    }

    private void OnNavigationTab(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var tab))
        {
            SetNavigationTab(tab);
        }
    }

    private void SetNavigationTab(int tab)
    {
        navigationTab = tab;
        SetSelected(OutlineTab, tab == 0);
        SetSelected(CitationsTab, tab == 1);
        SetSelected(TemplatesTab, tab == 2);
        SetSelected(FilesTab, tab == 3);
        RenderNavigation();
    }

    private void RenderNavigation()
    {
        NavigationBody.Children.Clear();
        FilesOutline.Visibility = VisibilityFor(navigationTab == 3);
        FilesOutlineBody.Children.Clear();
        switch (navigationTab)
        {
            case 3:
                RenderProjectFiles();
                PopulateOutline(FilesOutlineBody);
                break;
            case 0:
                PopulateOutline(NavigationBody);
                break;
            case 1:
                NavigationBody.Children.Add(Label("REFERENCIAS", 11, muted));
                if (showExample)
                {
                    for (var index = 0; index < exampleAuthors.Length; index++)
                    {
                        var content = new StackPanel { Spacing = 4 };
                        content.Children.Add(Label($"[{index + 1}] {exampleAuthors[index]}", 12, ink, bold: true));
                        content.Children.Add(Label(exampleTitles[index], 11, muted));
                        var insert = QuietAction("Insertar cita");
                        insert.Foreground = accent;
                        insert.Click += (_, _) => FileStatus.Text = "Crea un documento para insertar una cita.";
                        content.Children.Add(insert);
                        NavigationBody.Children.Add(Frame(content, surface, new Thickness(9)));
                    }
                }
                else
                {
                    if (externalLatex && latexDraft is { } source)
                    {
                        foreach (System.Text.RegularExpressions.Match reference in System.Text.RegularExpressions.Regex.Matches(
                            source, @"(?m)^[ \t]*\\bibitem(?:\[[^\r\n\]]*\])?\{([^{}\r\n]+)\}([^\r\n]*)"))
                        {
                            var detail = reference.Groups[2].Value.Trim().Replace(@"\textit{", "", StringComparison.Ordinal)
                                .Replace("}", "", StringComparison.Ordinal);
                            var link = QuietAction(detail.Length == 0 ? reference.Groups[1].Value : detail);
                            var line = 1u + (uint)source.AsSpan(0, reference.Index).Count('\n');
                            link.Click += (_, _) => HighlightSourceLine(source, line);
                            NavigationBody.Children.Add(link);
                        }
                    }
                    else
                    {
                        foreach (var citation in academicElements.OfType<TeXSync.Interop.AcademicElement.Citation>())
                        {
                            NavigationBody.Children.Add(Frame(Label($"{citation.Author} ({citation.Year})\n{citation.Title}", 12, ink),
                                surface, new Thickness(9)));
                        }
                    }
                    var add = QuietAction("+ Insertar cita");
                    add.Click += OnInsertCitation;
                    NavigationBody.Children.Add(add);
                }
                break;
            case 2:
                NavigationBody.Children.Add(Label("MIS PLANTILLAS", 11, muted));
                var openTemplate = QuietAction("Crear desde plantilla");
                openTemplate.Click += OnOpenTemplate;
                NavigationBody.Children.Add(openTemplate);
                var saveTemplate = QuietAction("Guardar como plantilla");
                saveTemplate.IsEnabled = !showExample;
                saveTemplate.Click += OnSaveTemplate;
                NavigationBody.Children.Add(saveTemplate);
                var example = QuietAction("Abrir tesis de demostración");
                example.Click += OnShowExample;
                NavigationBody.Children.Add(example);
                NavigationBody.Children.Add(Label("FLUJOS RÁPIDOS", 11, muted));
                AddPreset("Código LaTeX ↔ PDF", "Código y vista PDF en paralelo.", DocumentView.Latex, DocumentView.Pdf);
                AddPreset("Visual ↔ Word (.docx)", "Edición visual junto a la hoja de Word.", DocumentView.Visual, DocumentView.Word);
                AddPreset("Código LaTeX ↔ Word (.docx)", "Código a la izquierda y documento a la derecha.", DocumentView.Latex, DocumentView.Word);
                AddPreset("Visual ↔ PowerPoint (.pptx)", "Edición visual junto a las diapositivas.", DocumentView.Visual, DocumentView.PowerPoint);
                break;
        }
    }

    private void PopulateOutline(StackPanel body)
    {
        if (showExample)
        {
            body.Children.Add(Label("ESTRUCTURA (4)", 11, muted));
            for (var index = 0; index < exampleBlocks.Length; index++)
            {
                var selected = index;
                var button = QuietAction(exampleBlocks[index]);
                button.Background = index == selectedBlock ? selectedSurface : transparent;
                button.Foreground = index == selectedBlock ? accent : muted;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Click += (_, _) => SelectExampleBlock(selected);
                body.Children.Add(button);
            }
        }
        else if (externalLatex && latexDraft is { } source)
        {
            foreach (System.Text.RegularExpressions.Match heading in System.Text.RegularExpressions.Regex.Matches(
                source, @"(?m)^[ \t]*\\(?:section|subsection|subsubsection|frametitle)\*?\{([^{}\r\n]+)\}"))
            {
                var button = QuietAction(heading.Groups[1].Value);
                var line = 1u + (uint)source.AsSpan(0, heading.Index).Count('\n');
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Click += (_, _) => HighlightSourceLine(source, line);
                body.Children.Add(button);
            }
        }
        else
        {
            RenderProjectOutline(body);
        }
    }

    private void AddPreset(string title, string detail, DocumentView left, DocumentView right)
    {
        var content = new StackPanel { Spacing = 3 };
        content.Children.Add(Label(title, 12, ink, bold: true));
        content.Children.Add(Label(detail, 11, muted));
        var button = new Button
        {
            Content = content, Background = surface, BorderBrush = hairline, BorderThickness = new Thickness(1),
            Padding = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        button.Click += (_, _) =>
        {
            SetViews(left, right);
            ApplyLayout(LayoutMode.Split);
        };
        NavigationBody.Children.Add(button);
    }

    private void RenderComments()
    {
        CommentsBody.Children.Clear();
        ExampleComposer.Visibility = VisibilityFor(showExample);
        CommentCount.Text = showExample ? exampleComments.Count(item => !item.Resolved).ToString() : "0";
        if (!showExample)
        {
            CommentsBody.Children.Add(Label("Los comentarios anclados todavía no están disponibles para este documento.", 12, muted));
            return;
        }
        foreach (var (item, index) in exampleComments.Select((value, index) => (value, index)))
        {
            var content = new StackPanel { Spacing = 4 };
            var heading = new Grid { ColumnSpacing = 4 };
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var author = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            author.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 7, Height = 7,
                Fill = item.Author == "María" ? Brush(194, 65, 12) : accent,
            });
            author.Children.Add(Label(item.Author, 12, ink, bold: true));
            heading.Children.Add(author);
            var resolve = QuietAction(item.Resolved ? "Reabrir" : "Resolver");
            resolve.FontSize = 11;
            Grid.SetColumn(resolve, 1);
            resolve.Click += (_, _) =>
            {
                exampleComments[index] = item with { Resolved = !item.Resolved };
                RenderComments();
            };
            heading.Children.Add(resolve);
            content.Children.Add(heading);
            content.Children.Add(Label($"En: {item.Anchor}", 11, muted));
            content.Children.Add(Label(item.Body, 12.5, ink));
            CommentsBody.Children.Add(Frame(content, item.Resolved ? chrome : surface, new Thickness(10)));
        }
        CommentAnchor.Text = $"Anclado a: {exampleBlocks[selectedBlock]}";
    }

    private void OnAddComment(object sender, RoutedEventArgs args)
    {
        var text = CommentText.Text.Trim();
        if (showExample && text.Length > 0)
        {
            exampleComments.Insert(0, new ExampleComment("Tú", exampleBlocks[selectedBlock], text));
            CommentText.Text = "";
            RenderComments();
        }
    }

    private static Viewbox ExamplePlot(double scale)
    {
        var plot = new Canvas { Width = 320, Height = 105 };
        plot.Children.Add(new Image
        {
            Source = new SvgImageSource(new Uri("ms-appx:///Assets/respuesta_pid.svg")),
            Width = 320, Height = 105,
        });
        var reference = Label("Referencia", 9, Brush(82, 82, 91));
        Canvas.SetLeft(reference, 242);
        Canvas.SetTop(reference, 16);
        plot.Children.Add(reference);
        var time = Label("Tiempo (s)", 9, Brush(82, 82, 91));
        Canvas.SetLeft(time, 150);
        Canvas.SetTop(time, 92);
        plot.Children.Add(time);
        var view = new Viewbox { Child = plot, MaxWidth = 255 * scale, MaxHeight = 84 * scale };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(view, "Gráfica de respuesta al escalón con referencia y tiempo");
        return view;
    }
}
