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
        var shell = new Grid { Background = chrome, Padding = new Thickness(34, 26, 34, 24),
            MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Stretch };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition());
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 0, 20) };
        header.Children.Add(Label("TeXSync", 17, ink, bold: true));
        header.Children.Add(Label("Tus proyectos", 38, ink, serif: true));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        AddAction("Nuevo proyecto", OnNewDocument);
        AddAction("Abrir carpeta", OnOpenProjectFolder);
        AddAction("Abrir archivo", OnOpenProject);
        AddAction("Importar Word o PowerPoint", OnOpenOffice);
        AddAction("Abrir plantilla", OnOpenTemplate);
        AddAction("Temas y fuentes", OnAppearance);
        AddAction("Abrir editor", (_, _) => HideLauncher());
        header.Children.Add(new ScrollViewer { Content = actions, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var engineBar = new Grid { ColumnDefinitions =
            { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            ColumnSpacing = 10 };
        engineLauncherProgress = new ProgressRing { Width = 18, Height = 18, Visibility = Visibility.Collapsed };
        engineLauncherStatus = Label("", 12, muted);
        engineLauncherStatus.VerticalAlignment = VerticalAlignment.Center;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(engineLauncherStatus,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        engineLauncherAction = new Button { Visibility = Visibility.Collapsed };
        engineLauncherAction.Click += OnEngineAction;
        Grid.SetColumn(engineLauncherStatus, 1);
        Grid.SetColumn(engineLauncherAction, 2);
        engineBar.Children.Add(engineLauncherProgress);
        engineBar.Children.Add(engineLauncherStatus);
        engineBar.Children.Add(engineLauncherAction);
        header.Children.Add(Frame(engineBar, surface, new Thickness(10, 7, 10, 7)));
        shell.Children.Add(header);
        var content = new Grid { ColumnSpacing = 20 };
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetRow(content, 1);
        shell.Children.Add(content);

        var listPanel = new Grid { RowSpacing = 8 };
        listPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listPanel.RowDefinitions.Add(new RowDefinition());
        var search = new TextBox { PlaceholderText = "Buscar proyecto o ruta" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "Buscar en proyectos recientes");
        listPanel.Children.Add(search);
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
        Grid.SetRow(list, 1);
        listPanel.Children.Add(list);
        content.Children.Add(listPanel);
        var preview = new StackPanel { Spacing = 10 };
        var previewTitle = Label("Vista previa", 22, paperInk, bold: true);
        var previewText = Label("Selecciona un proyecto reciente.", 15, paperInk, serif: true);
        var previewPath = Label("", 12, paperMuted);
        var open = new Button { Content = "Abrir proyecto", IsEnabled = false };
        preview.Children.Add(previewTitle);
        preview.Children.Add(previewPath);
        preview.Children.Add(previewText);
        preview.Children.Add(open);
        var card = Frame(new ScrollViewer { Content = preview }, paperBackground, new Thickness(22));
        Grid.SetColumn(card, 1);
        content.Children.Add(card);

        launcherStatus = Label("", 12, muted);
        launcherStatus.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(launcherStatus, 2);
        shell.Children.Add(launcherStatus);
        IReadOnlyList<RecentWorkspace> recents = [];
        var frame = new Grid { Background = chrome };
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
            var selected = list.SelectedItem as RecentWorkspace;
            previewTitle.Text = selected?.Title ?? "Vista previa";
            previewPath.Text = selected?.Path ?? "";
            previewText.Text = selected is null ? "Selecciona un proyecto reciente."
                : selected.Preview.Length == 0 ? "Proyecto sin texto." : selected.Preview;
            open.IsEnabled = selected is not null;
        }

        search.TextChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) => UpdatePreview();
        list.ItemClick += (_, _) => UpdatePreview();
        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedItem is RecentWorkspace selected)
            {
                OpenRecent(selected);
            }
        };
        open.Click += (_, _) =>
        {
            if (list.SelectedItem is RecentWorkspace selected)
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

        void AddAction(string text, RoutedEventHandler action)
        {
            var button = new Button { Content = text };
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
            engineLauncherStatus = null;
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
