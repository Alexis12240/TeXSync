using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using TeXSync.Interop;
using Windows.Foundation;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private static readonly string[] LauncherTemplates =
        ["En blanco", "Informe académico", "Presentación editorial", "Artículo", "Defensa de ingeniería"];
    private Grid? launcher;
    private TextBlock? launcherStatus;
    private int launcherLoad;
    private Task recentWrites = Task.CompletedTask;

    private void OnLauncher(object sender, RoutedEventArgs args) => _ = RunWindowAction(() => ShowLauncherAsync());

    private async Task ShowLauncherAsync(bool animate = false)
    {
        if (launcher is not null || closed)
        {
            return;
        }

        FinishTitleEdit(commit: true);
        finishPreviewEdit?.Invoke(true);

        var frame = new Grid { Background = chrome };
        frame.Children.Add(LauncherBackdrop());
        var shell = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition(), new ColumnDefinition() },
        };
        frame.Children.Add(shell);

        var sidebar = new Grid
        {
            RowSpacing = 16,
            Padding = new Thickness(14, 20, 14, 16),
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition(),
                new RowDefinition { Height = GridLength.Auto } },
        };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
        brand.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///Assets/Square44x44Logo.png")), Width = 24, Height = 24,
        });
        var brandName = Label("TeXSync", 15, ink, bold: true);
        brandName.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(brandName);
        sidebar.Children.Add(brand);

        var navigation = new StackPanel { Spacing = 4 };
        Grid.SetRow(navigation, 1);
        sidebar.Children.Add(navigation);
        var footer = new StackPanel { Spacing = 5 };
        Grid.SetRow(footer, 2);
        sidebar.Children.Add(footer);
        var navLabels = new List<TextBlock>();

        var launcherBody = new StackPanel { Spacing = 24, MaxWidth = 990, HorizontalAlignment = HorizontalAlignment.Stretch };
        var browse = new ScrollViewer
        {
            Content = launcherBody, Padding = new Thickness(26, 22, 26, 22),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        Grid.SetColumn(browse, 1);
        shell.Children.Add(browse);
        shell.Children.Add(new Border { Background = chrome, BorderBrush = hairline,
            BorderThickness = new Thickness(0, 0, 1, 0), Child = sidebar });

        var heading = new StackPanel { Spacing = 5 };
        heading.Children.Add(Label("Empieza a escribir", 34, ink, serif: true));
        heading.Children.Add(Label("Crea un documento o retoma un proyecto.", 14, muted));
        var create = PrimaryButton("Nuevo documento", "\uE710");
        create.Click += OnNewDocument;
        var hero = new Grid
        {
            RowSpacing = 12, ColumnSpacing = 14,
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition { Height = GridLength.Auto } },
        };
        hero.Children.Add(heading);
        hero.Children.Add(create);
        launcherBody.Children.Add(hero);

        var templatePanel = new StackPanel { Spacing = 11 };
        launcherBody.Children.Add(templatePanel);
        var templateHeader = new LauncherWrapPanel { Gap = 8 };
        var filters = new LauncherWrapPanel { Gap = 4 };
        templateHeader.Children.Add(filters);
        var own = QuietAction("Abrir plantilla propia…");
        own.Click += OnOpenTemplate;
        templateHeader.Children.Add(own);
        templatePanel.Children.Add(templateHeader);

        var gallery = new LauncherWrapPanel { Gap = 8 };
        templatePanel.Children.Add(gallery);
        var choices = new Button[LauncherTemplates.Length];
        var filterButtons = new List<Button>();

        var history = new StackPanel { Spacing = 8 };
        launcherBody.Children.Add(history);
        var search = new TextBox { PlaceholderText = "Buscar proyecto o ruta", MaxWidth = 300,
            MinWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(search, "Buscar en proyectos recientes");
        history.Children.Add(Label("Recientes", 15, ink, bold: true));
        history.Children.Add(search);
        var list = new StackPanel();
        launcherStatus = Label("", 12, muted);
        history.Children.Add(list);
        history.Children.Add(launcherStatus);

        var detail = new Grid
        {
            Background = chrome, RowSpacing = 12, Padding = new Thickness(16),
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition(),
                new RowDefinition { Height = GridLength.Auto } },
        };
        var detailsHeader = new StackPanel { Spacing = 7 };
        var previewTitle = Label("", 16, ink, bold: true);
        var previewType = Label("", 12, muted);
        detailsHeader.Children.Add(previewTitle);
        detailsHeader.Children.Add(previewType);
        var back = QuietAction("‹");
        var next = QuietAction("›");
        AutomationProperties.SetName(back, "Página anterior de la plantilla");
        AutomationProperties.SetName(next, "Página siguiente de la plantilla");
        var pager = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var pages = Label("", 12, muted);
        pages.VerticalAlignment = VerticalAlignment.Center;
        pager.Children.Add(back);
        pager.Children.Add(pages);
        pager.Children.Add(next);
        detailsHeader.Children.Add(pager);
        detail.Children.Add(detailsHeader);
        var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center };
        var previewScroll = new ScrollViewer
        {
            Content = preview, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
        };
        Grid.SetRow(previewScroll, 1);
        detail.Children.Add(previewScroll);
        var open = PrimaryButton("Usar plantilla", "\uE8E5");
        Grid.SetRow(open, 2);
        detail.Children.Add(open);
        var detailFrame = new Border { BorderBrush = hairline, BorderThickness = new Thickness(1, 0, 0, 0), Child = detail };
        Grid.SetColumn(detailFrame, 2);
        shell.Children.Add(detailFrame);
        var inlinePreview = false;

        var engineBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        engineLauncherProgress = new ProgressRing { Width = 16, Height = 16 };
        engineLauncherStatus = Label("", 11, muted);
        engineLauncherGlyph = new FontIcon { FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(engineLauncherStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        engineLauncherAction = new Button { Padding = new Thickness(5) };
        engineLauncherAction.Click += OnEngineAction;
        engineBar.Children.Add(engineLauncherGlyph);
        engineBar.Children.Add(engineLauncherProgress);
        engineBar.Children.Add(engineLauncherAction);
        var enginePanel = new StackPanel { Spacing = 4 };
        enginePanel.Children.Add(engineBar);
        enginePanel.Children.Add(engineLauncherStatus);
        engineLauncherCard = Frame(enginePanel, surface, new Thickness(8, 5, 8, 5));
        engineLauncherCard.HorizontalAlignment = HorizontalAlignment.Left;

        int? selectedTemplate = 0;
        var page = 0;
        RecentWorkspace? selectedRecent = null;
        IReadOnlyList<RecentWorkspace> recents = [];

        var home = AddNav(navigation, "Inicio", "\uE80F");
        var templates = AddNav(navigation, "Plantillas", "\uE81E");
        home.Click += (_, _) =>
        {
            history.Visibility = Visibility.Visible;
            browse.ChangeView(null, 0, null);
            SetSection(false);
        };
        templates.Click += (_, _) =>
        {
            history.Visibility = Visibility.Collapsed;
            browse.ChangeView(null, 0, null);
            SetSection(true);
        };
        AddNav(navigation, "Abrir archivo", "\uE8E5").Click += OnOpenProject;
        AddNav(navigation, "Abrir carpeta", "\uE838").Click += OnOpenProjectFolder;
        AddNav(navigation, "Importar Office", "\uE8B5").Click += OnOpenOffice;
        AddNav(footer, "Configuración", "\uE713").Click += OnAppearance;
        AddNav(footer, "Volver al editor", "\uE70F").Click += (_, _) => HideLauncher();
        footer.Children.Add(engineLauncherCard);

        foreach (var template in new[] { 0, 1, 3, 2, 4 })
        {
            var presentation = IsPresentationTemplate(template);
            var tile = new StackPanel { Spacing = 5 };
            tile.Children.Add(new Border { Child = LauncherTemplatePreview(template, 0, thumbnail: true), Height = 120 });
            var tileTitle = Label(LauncherTemplates[template], 12, ink, bold: true);
            tileTitle.MinHeight = 34;
            tile.Children.Add(tileTitle);
            tile.Children.Add(Label(presentation ? "PPTX · 16:9" : "DOCX · PDF", 11, muted));
            var button = new Button { Content = tile, Background = chrome, BorderBrush = hairline,
                Padding = new Thickness(7), Width = presentation ? 152 : 112,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top };
            AutomationProperties.SetName(button, $"Ver plantilla {LauncherTemplates[template]}");
            button.Click += (_, _) =>
            {
                selectedTemplate = template;
                selectedRecent = null;
                page = 0;
                RenderRecents();
                UpdatePreview();
                BringPreviewIntoView();
            };
            choices[template] = button;
            gallery.Children.Add(button);
        }
        foreach (var (label, filter) in new[] { ("Todas", 0), ("Documentos", 1), ("Presentaciones", 2) })
        {
            var button = QuietAction(label);
            button.Click += (_, _) => FilterTemplates(filter);
            filterButtons.Add(button);
            filters.Children.Add(button);
        }

        search.TextChanged += (_, _) => RenderRecents();
        back.Click += (_, _) => { page--; UpdatePreview(); };
        next.Click += (_, _) => { page++; UpdatePreview(); };
        open.Click += (_, _) =>
        {
            if (selectedTemplate is int template)
            {
                NewProject(template);
            }
            else if (selectedRecent is { } recent)
            {
                OpenRecent(recent);
            }
        };
        shell.SizeChanged += (_, args) =>
        {
            var width = args.NewSize.Width;
            var narrow = width < 1050;
            shell.ColumnDefinitions[0].Width = new GridLength(narrow ? 62 : 182);
            var previewBelow = width < 1000;
            shell.ColumnDefinitions[2].Width = new GridLength(previewBelow ? 0 : Math.Clamp(width * .27, 212, 415));
            if (previewBelow != inlinePreview)
            {
                inlinePreview = previewBelow;
                if (previewBelow)
                {
                    shell.Children.Remove(detailFrame);
                    launcherBody.Children.Add(detailFrame);
                }
                else
                {
                    launcherBody.Children.Remove(detailFrame);
                    shell.Children.Add(detailFrame);
                }
                detailFrame.BorderThickness = previewBelow ? new Thickness(1) : new Thickness(1, 0, 0, 0);
                previewScroll.VerticalScrollMode = previewBelow ? ScrollMode.Disabled : ScrollMode.Enabled;
            }
            brandName.Visibility = VisibilityFor(!narrow);
            foreach (var label in navLabels)
            {
                label.Visibility = VisibilityFor(!narrow);
            }
            browse.Padding = narrow ? new Thickness(14, 18, 14, 18) : new Thickness(26, 22, 26, 22);
            var sideBySide = width >= 1050;
            Grid.SetColumn(create, sideBySide ? 1 : 0);
            Grid.SetRow(create, sideBySide ? 0 : 1);
            create.HorizontalAlignment = sideBySide ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        };

        FilterTemplates(0);
        launcher = frame;
        WorkspaceContent.IsEnabled = false;
        if (animate)
        {
            RevealLauncher(frame, shell);
        }
        Root.Children.Add(frame);
        _ = RunWindowAction(CheckLatexEngineAsync);
        RefreshEngineActions();
        var load = ++launcherLoad;

        try
        {
            await recentWrites;
            recents = await Task.Run(() =>
            {
                using var index = new DocumentSession();
                return index.ProjectHistory();
            });
            if (load == launcherLoad && !closed)
            {
                RenderRecents();
            }
        }
        catch (InvalidOperationException error)
        {
            if (load == launcherLoad && launcherStatus is not null && !closed)
            {
                launcherStatus.Text = error.Message;
            }
        }

        void SetSection(bool showTemplates)
        {
            home.Background = showTemplates ? chrome : selectedSurface;
            templates.Background = showTemplates ? selectedSurface : chrome;
            if (showTemplates && selectedTemplate is null)
            {
                FilterTemplates(0);
                selectedTemplate = 0;
                selectedRecent = null;
                RenderRecents();
                UpdatePreview();
            }
        }

        Button AddNav(StackPanel target, string label, string glyph)
        {
            var text = Label(label, 13, ink);
            text.VerticalAlignment = VerticalAlignment.Center;
            navLabels.Add(text);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 15, Foreground = ink });
            row.Children.Add(text);
            var button = new Button { Content = row, Background = chrome, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
            target.Children.Add(button);
            return button;
        }

        void FilterTemplates(int filter)
        {
            for (var i = 0; i < choices.Length; i++)
            {
                var presentation = IsPresentationTemplate(i);
                choices[i].Visibility = VisibilityFor(filter == 0 || presentation == (filter == 2));
            }
            for (var i = 0; i < filterButtons.Count; i++)
            {
                filterButtons[i].Background = i == filter ? selectedSurface : chrome;
            }
            if (selectedTemplate is int current && choices[current].Visibility == Visibility.Collapsed)
            {
                selectedTemplate = Array.FindIndex(choices, choice => choice.Visibility == Visibility.Visible);
                page = 0;
            }
            UpdatePreview();
        }

        void RenderRecents()
        {
            list.Children.Clear();
            var query = search.Text.Trim();
            var results = recents.Where(item => item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || item.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            launcherStatus!.Text = results.Length > 0 ? "" : query.Length > 0 ? "No hay coincidencias."
                : "Los proyectos que abras o guardes aparecerán aquí.";
            foreach (var recent in results)
            {
                var name = Label(recent.Title, 13, ink, bold: true);
                var path = Label(recent.Path, 11, muted);
                path.TextWrapping = TextWrapping.NoWrap;
                path.TextTrimming = TextTrimming.CharacterEllipsis;
                var metadata = new StackPanel { Spacing = 2, Children = { name, path } };
                var row = new Grid { ColumnSpacing = 10,
                    ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
                row.Children.Add(LauncherFormatIcon(recent.Path, 28));
                Grid.SetColumn(metadata, 1);
                row.Children.Add(metadata);
                var button = new Button { Content = row, Background = recent == selectedRecent ? selectedSurface : chrome,
                    BorderBrush = hairline, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 3),
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(button, recent.Title);
                ToolTipService.SetToolTip(button, recent.Path);
                button.Click += (_, _) =>
                {
                    selectedRecent = recent;
                    selectedTemplate = null;
                    foreach (var item in list.Children.OfType<Button>())
                    {
                        item.Background = ReferenceEquals(item, button) ? selectedSurface : chrome;
                    }
                    UpdatePreview();
                    BringPreviewIntoView();
                };
                button.DoubleTapped += (_, _) => OpenRecent(recent);
                list.Children.Add(button);
            }
        }

        void BringPreviewIntoView()
        {
            if (inlinePreview)
            {
                detailFrame.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
            }
        }

        void UpdatePreview()
        {
            for (var i = 0; i < choices.Length; i++)
            {
                choices[i].BorderBrush = selectedTemplate == i ? accent : hairline;
            }
            open.IsEnabled = selectedTemplate.HasValue || selectedRecent is not null;
            if (selectedTemplate is int template)
            {
                var presentation = IsPresentationTemplate(template);
                previewTitle.Text = LauncherTemplates[template];
                previewType.Text = presentation ? "Plantilla · presentación 16:9" : "Plantilla · documento";
                var count = presentation ? TemplateContent(template, LauncherTemplates[template]).Split("\n\n").Length : 1;
                page = Math.Clamp(page, 0, count - 1);
                pages.Text = $"{page + 1} de {count}";
                back.IsEnabled = page > 0;
                next.IsEnabled = page + 1 < count;
                pager.Visibility = VisibilityFor(count > 1);
                preview.Content = LauncherTemplatePreview(template, page, thumbnail: false);
                ((TextBlock)((StackPanel)open.Content).Children[1]).Text = "Usar plantilla";
            }
            else
            {
                previewTitle.Text = selectedRecent?.Title ?? "Vista previa";
                previewType.Text = selectedRecent is null ? "" : "Proyecto reciente";
                pager.Visibility = Visibility.Collapsed;
                var paper = Frame(Label(string.IsNullOrWhiteSpace(selectedRecent?.Preview) ? "" : selectedRecent.Preview,
                    14, paperInk, serif: true), paperBackground, new Thickness(20));
                paper.MinHeight = 250;
                preview.Content = paper;
                ((TextBlock)((StackPanel)open.Content).Children[1]).Text = "Abrir proyecto";
            }
        }
    }

    private sealed class LauncherWrapPanel : Panel
    {
        public double Gap { get; init; }

        protected override Size MeasureOverride(Size availableSize) => Layout(availableSize.Width, arrange: false);

        protected override Size ArrangeOverride(Size finalSize)
        {
            Layout(finalSize.Width, arrange: true);
            return finalSize;
        }

        private Size Layout(double width, bool arrange)
        {
            double x = 0, y = 0, rowHeight = 0, usedWidth = 0;
            foreach (var child in Children)
            {
                if (child.Visibility == Visibility.Collapsed)
                {
                    continue;
                }
                if (!arrange)
                {
                    child.Measure(new Size(width, double.PositiveInfinity));
                }
                var size = child.DesiredSize;
                if (x > 0 && x + size.Width > width)
                {
                    y += rowHeight + Gap;
                    x = 0;
                    rowHeight = 0;
                }
                if (arrange)
                {
                    child.Arrange(new Rect(x, y, size.Width, size.Height));
                }
                usedWidth = Math.Max(usedWidth, x + size.Width);
                x += size.Width + Gap;
                rowHeight = Math.Max(rowHeight, size.Height);
            }
            return new Size(usedWidth, y + rowHeight);
        }
    }

    private Button PrimaryButton(string text, string glyph)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13 });
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return new Button
        {
            Content = row, Background = Brush(30, 64, 175), Foreground = Brush(255, 255, 255),
            Padding = new Thickness(12, 7, 12, 7), VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private FrameworkElement LauncherTemplatePreview(int template, int page, bool thumbnail)
    {
        var presentation = IsPresentationTemplate(template);
        var title = LauncherTemplates[template];
        var sections = TemplateContent(template, title).Split("\n\n");
        var foreground = presentation ? new SolidColorBrush(Microsoft.UI.Colors.White) : paperInk;
        var artwork = new StackPanel { Spacing = thumbnail ? 4 : 9, VerticalAlignment = VerticalAlignment.Center };
        artwork.Children.Add(LauncherFormatIcon(presentation ? "plantilla.pptx" : "plantilla.docx", thumbnail ? 16 : 24));
        if (presentation)
        {
            artwork.Children.Add(Label(sections[page], thumbnail ? 12 : 22, foreground, bold: true, serif: template == 2));
        }
        else if (template != 0)
        {
            artwork.Children.Add(Label(title, thumbnail ? 11 : 22, foreground, bold: true, serif: true));
            artwork.Children.Add(new Border { Background = accent, Height = 2, MaxWidth = thumbnail ? 50 : 100,
                HorizontalAlignment = HorizontalAlignment.Left });
            foreach (var section in sections.Take(thumbnail ? 3 : sections.Length))
            {
                artwork.Children.Add(Label(section, thumbnail ? 8 : 14, foreground, serif: true));
            }
        }
        var background = template switch
        {
            2 => Brush(82, 56, 51),
            4 => Brush(24, 52, 91),
            _ => paperBackground,
        };
        var paper = Frame(artwork, background, new Thickness(thumbnail ? 8 : 22));
        paper.Height = thumbnail ? (presentation ? 77 : 120) : double.NaN;
        if (!thumbnail)
        {
            if (presentation)
            {
                paper.Width = 384;
                paper.Height = 216;
                return new Viewbox { Child = paper, StretchDirection = StretchDirection.DownOnly, MaxWidth = 384 };
            }
            paper.MinHeight = 355;
            paper.MaxWidth = 300;
        }
        return paper;
    }

    private static Image LauncherFormatIcon(string path, int size)
    {
        var name = path.AsSpan((path.AsSpan().LastIndexOfAny('/', '\\') + 1)..);
        var dot = name.LastIndexOf('.');
        var extension = dot < 0 ? "" : name[dot..].ToString().ToLowerInvariant();
        var format = extension switch
        {
            ".docx" => "docx",
            ".pptx" => "pptx",
            ".pdf" => "pdf",
            ".tex" => "tex",
            ".bib" => "bib",
            ".epub" => "epub",
            ".html" or ".htm" => "html",
            ".md" => "md",
            _ => "texsync",
        };
        return new Image
        {
            Source = new BitmapImage(new Uri($"ms-appx:///Assets/Formats/png/format-{format}-{(size > 24 ? 32 : 24)}.png")),
            Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Left,
        };
    }

    private void HideLauncher()
    {
        if (launcher is { } visible)
        {
            Root.Children.Remove(visible);
            launcher = null;
            launcherStatus = null;
            engineLauncherCard = null;
            engineLauncherStatus = null;
            engineLauncherGlyph = null;
            engineLauncherAction = null;
            engineLauncherProgress = null;
            launcherLoad++;
        }
        WorkspaceContent.IsEnabled = true;
    }

    private void OpenRecent(RecentWorkspace workspace)
    {
        _ = RunFileOperation(async () =>
        {
            if (!await ConfirmReplace("¿Abrir otro proyecto?", "Abrir"))
            {
                return;
            }
            var restored = await Task.Run(() => document.OpenProject(workspace.Path));
            if (!closed)
            {
                await ShowWorkingDocument(restored.Title, restored.Text, workspace.Path);
                SetDefaultViews();
                ApplyLayout(LayoutMode.Split);
                RestoreExternalSource(restored.ExternalSource);
            }
        });
    }

    private void RememberWorkspace(string path, string title, string text)
    {
        var preview = text[..Math.Min(text.Length, 850)];
        var previous = recentWrites;
        recentWrites = Task.Run(async () =>
        {
            try
            {
                await previous;
                using var index = new DocumentSession();
                index.ProjectHistory(new RecentWorkspace(path, title, preview));
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceWarning($"No se pudo actualizar el historial de proyectos: {error}");
            }
        });
    }
}
