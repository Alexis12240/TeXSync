using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private Grid? launcher;
    private TextBlock? launcherStatus;
    private int launcherLoad;
    private Task recentWrites = Task.CompletedTask;

    private void OnLauncher(object sender, RoutedEventArgs args) => ShowLauncher();

    private async void ShowLauncher(bool animate = false)
    {
        if (launcher is not null || closed)
        {
            return;
        }
        FinishTitleEdit(commit: true);
        finishPreviewEdit?.Invoke(true);
        var shell = new Grid { Padding = new Thickness(34, 24, 34, 18),
            MaxWidth = 1250, HorizontalAlignment = HorizontalAlignment.Stretch };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition());
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new StackPanel { Spacing = 15, Margin = new Thickness(0, 0, 0, 22) };
        var nav = new Grid { ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        var branding = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
        branding.Children.Add(new ImageIcon { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/Square44x44Logo.png")), Width = 24, Height = 24 });
        var brandName = Label("TeXSync", 15, ink, bold: true);
        brandName.VerticalAlignment = VerticalAlignment.Center;
        branding.Children.Add(brandName);
        nav.Children.Add(branding);
        header.Children.Add(nav);
        var hero = new StackPanel { Spacing = 12 };
        hero.Children.Add(Label("Empieza a escribir", 47, new SolidColorBrush(Microsoft.UI.Colors.White), serif: true));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        AddAction("Nuevo documento", OnNewDocument, primary: true);
        AddAction("Abrir carpeta", OnOpenProjectFolder);
        AddAction("Abrir archivo", OnOpenProject);
        AddAction("Importar Office", OnOpenOffice);
        AddAction("Temas y fuentes", OnAppearance);
        AddAction("Abrir editor", (_, _) => HideLauncher());
        hero.Children.Add(new ScrollViewer { Content = actions, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var heroBrush = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        heroBrush.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 18, 31, 58), Offset = 0 });
        heroBrush.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 35, 60, 112), Offset = 1 });
        var feature = Frame(hero, heroBrush, new Thickness(28, 22, 28, 25), border: false);
        feature.CornerRadius = new CornerRadius(12);
        header.Children.Add(feature);
        var engineBar = new Grid { ColumnDefinitions =
            { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            ColumnSpacing = 10 };
        engineLauncherProgress = new ProgressRing { Width = 18, Height = 18, Visibility = Visibility.Collapsed };
        engineLauncherStatus = Label("", 12, muted);
        engineLauncherGlyph = new FontIcon { FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
        engineLauncherStatus.VerticalAlignment = VerticalAlignment.Center;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(engineLauncherStatus,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        engineLauncherAction = new Button { Visibility = Visibility.Collapsed };
        engineLauncherAction.Click += OnEngineAction;
        Grid.SetColumn(engineLauncherStatus, 1);
        Grid.SetColumn(engineLauncherAction, 2);
        engineBar.Children.Add(engineLauncherGlyph);
        engineBar.Children.Add(engineLauncherProgress);
        engineBar.Children.Add(engineLauncherStatus);
        engineBar.Children.Add(engineLauncherAction);
        engineLauncherCard = Frame(engineBar, surface, new Thickness(10, 5, 10, 5));
        engineLauncherCard.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(engineLauncherCard, 1);
        nav.Children.Add(engineLauncherCard);
        var templates = new StackPanel { Spacing = 7 };
        templates.Children.Add(Label("Plantillas", 14, ink, bold: true));
        int? selectedTemplate = null;
        var gallery = new Grid { ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition(), new ColumnDefinition() } };
        templates.Children.Add(gallery);
        var openTemplate = QuietAction("Abrir plantilla propia…");
        openTemplate.HorizontalAlignment = HorizontalAlignment.Left;
        openTemplate.Click += OnOpenTemplate;
        templates.Children.Add(openTemplate);
        shell.Children.Add(header);
        var content = new Grid { ColumnSpacing = 20 };
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetRow(content, 1);
        shell.Children.Add(content);

        var listPanel = new Grid { RowSpacing = 8 };
        listPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listPanel.RowDefinitions.Add(new RowDefinition());
        listPanel.Children.Add(Label("Recientes", 14, ink, bold: true));
        var search = new TextBox { PlaceholderText = "Buscar proyecto o ruta" };
        Grid.SetRow(search, 1);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "Buscar en proyectos recientes");
        listPanel.Children.Add(search);
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
        Grid.SetRow(list, 2);
        listPanel.Children.Add(list);
        var library = new Grid { RowSpacing = 17,
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() } };
        library.Children.Add(Frame(templates, surface, new Thickness(14)));
        Grid.SetRow(listPanel, 1);
        library.Children.Add(listPanel);
        content.Children.Add(library);
        var preview = new StackPanel { Spacing = 10 };
        var previewTitle = Label("Vista previa", 22, paperInk, bold: true);
        var previewText = Label("Selecciona un proyecto reciente.", 15, paperInk, serif: true);
        var previewPath = Label("", 12, paperMuted);
        var open = new Button { Content = "Abrir proyecto", IsEnabled = false };
        preview.Children.Add(previewTitle);
        preview.Children.Add(previewPath);
        preview.Children.Add(previewText);
        AddTemplate(0, "En blanco", "Empieza con una página vacía.", "\uE7C3");
        AddTemplate(1, "Informe", "Objetivo, metodología y resultados.", "\uE8A5");
        AddTemplate(2, "Presentación", "Estructura para diapositivas.", "\uE7F4");
        var previewPanel = new Grid { RowSpacing = 10,
            RowDefinitions = { new RowDefinition(), new RowDefinition { Height = GridLength.Auto } } };
        previewPanel.Children.Add(new ScrollViewer { Content = preview, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetRow(open, 1);
        previewPanel.Children.Add(open);
        var card = Frame(previewPanel, paperBackground, new Thickness(22));
        Grid.SetColumn(card, 1);
        content.Children.Add(card);

        launcherStatus = Label("", 12, muted);
        launcherStatus.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(launcherStatus, 2);
        shell.Children.Add(launcherStatus);
        IReadOnlyList<RecentWorkspace> recents = [];
        var frame = new Grid { Background = chrome };
        frame.Children.Add(LauncherBackdrop());
        frame.Children.Add(shell);
        launcher = frame;
        Root.Children.Add(frame);
        WorkspaceContent.IsEnabled = false;
        if (animate)
        {
            RevealLauncher(frame, shell);
        }
        _ = CheckLatexEngineAsync();
        RefreshEngineActions();
        var load = ++launcherLoad;

        void Filter()
        {
            var query = search.Text.Trim();
            var selected = list.SelectedItem as RecentWorkspace;
            var items = recents.Where(project => project.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || project.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource = items;
            list.SelectedItem = selected is not null && items.Contains(selected) ? selected : items.FirstOrDefault();
        }

        void UpdatePreview()
        {
            if (selectedTemplate is int template)
            {
                previewTitle.Text = template switch { 1 => "Informe", 2 => "Presentación", _ => "En blanco" };
                previewPath.Text = template == 2 ? "PowerPoint · diapositivas editables" : "Documento editable";
                var sample = TemplateContent(template, "Título de la presentación");
                previewText.Text = sample.Length == 0 ? "Página en blanco." : sample;
                open.Content = "Usar plantilla";
                open.IsEnabled = true;
                return;
            }
            var selected = list.SelectedItem as RecentWorkspace;
            open.Content = "Abrir proyecto";
            previewTitle.Text = selected?.Title ?? "Vista previa";
            previewPath.Text = selected?.Path ?? "";
            previewText.Text = selected is null ? "Selecciona un proyecto reciente."
                : selected.Preview.Length == 0 ? "Proyecto sin texto." : selected.Preview;
            open.IsEnabled = selected is not null;
        }

        search.TextChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not null)
            {
                selectedTemplate = null;
            }
            UpdatePreview();
        };
        list.ItemClick += (_, _) =>
        {
            selectedTemplate = null;
            UpdatePreview();
        };
        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedItem is RecentWorkspace selected)
            {
                OpenRecent(selected);
            }
        };
        open.Click += (_, _) =>
        {
            if (selectedTemplate is int template)
            {
                NewProject(template);
            }
            else if (list.SelectedItem is RecentWorkspace selected)
            {
                OpenRecent(selected);
            }
        };
        try
        {
            await recentWrites;
            recents = await Task.Run(() =>
            {
                using var index = new DocumentSession();
                return index.ProjectHistory();
            });
            if (load == launcherLoad && !closed && launcher is not null)
            {
                Filter();
                launcherStatus.Text = recents.Count == 0 ? "Los proyectos que abras o guardes aparecerán aquí." : "";
            }
        }
        catch (InvalidOperationException error)
        {
            if (load == launcherLoad && launcherStatus is not null && !closed)
            {
                launcherStatus.Text = error.Message;
            }
        }

        void AddTemplate(int index, string title, string description, string glyph)
        {
            var tile = new StackPanel { Spacing = 6 };
            var image = new Grid { Height = 60, Background = selectedSurface };
            image.Children.Add(new FontIcon { Glyph = glyph, FontSize = 25, Foreground = accent });
            tile.Children.Add(image);
            tile.Children.Add(Label(title, 14, ink, bold: true));
            tile.Children.Add(Label(description, 11, muted));
            var button = new Button { Content = tile, Background = surface, BorderBrush = hairline,
                Padding = new Thickness(11, 8, 11, 8), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"Ver plantilla {title}");
            Grid.SetColumn(button, index);
            button.Click += (_, _) =>
            {
                list.SelectedIndex = -1;
                selectedTemplate = index;
                foreach (var choice in gallery.Children.OfType<Button>())
                {
                    choice.BorderBrush = ReferenceEquals(choice, button) ? accent : hairline;
                }
                UpdatePreview();
            };
            gallery.Children.Add(button);
        }

        void AddAction(string text, RoutedEventHandler action, bool primary = false)
        {
            var button = new Button { Content = text };
            button.Background = primary ? new SolidColorBrush(Microsoft.UI.Colors.White) : surface;
            button.Foreground = primary ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 26, 47, 87)) : ink;
            button.Click += action;
            actions.Children.Add(button);
        }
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

    private async void OpenRecent(RecentWorkspace workspace)
    {
        await RunFileOperation(async () =>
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
            await previous;
            try
            {
                using var index = new DocumentSession();
                index.ProjectHistory(new RecentWorkspace(path, title, preview));
            }
            catch (InvalidOperationException)
            {
                // An unavailable recent-project index does not prevent opening or saving a project.
            }
        });
    }
}
