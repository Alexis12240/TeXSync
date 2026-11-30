// SPDX-License-Identifier: Apache-2.0
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TeXSync.App;

internal sealed class SettingsView : UserControl
{
    private readonly NavigationView navigation = new()
    {
        PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
        IsSettingsVisible = false,
        IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
        IsPaneToggleButtonVisible = false,
        OpenPaneLength = 226,
    };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Grid root = new();
    private readonly ResourceDictionary icons = Application.Current.Resources.MergedDictionaries
        .Single(dictionary => dictionary.ContainsKey("DuotoneIcon24Template"));
    private readonly Dictionary<int, StackPanel> pages = new();

    internal SettingsView(Func<int, StackPanel> buildPage, Action close)
    {
        var header = new Grid { Margin = new Thickness(20, 8, 20, 8) };
        header.Children.Add(new TextBlock { Text = "Configuración", FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        var back = new Button { Content = "Cerrar", HorizontalAlignment = HorizontalAlignment.Right };
        back.Click += (_, _) => close();
        back.Loaded += (_, _) => back.Focus(FocusState.Programmatic);
        KeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Escape) return;
            args.Handled = true;
            close();
        };
        header.Children.Add(back);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(header);
        string[] sections = ["Apariencia", "Tipografía y Fuentes", "Motor LaTeX y Paquetes", "Editor y Visores", "Proyecto y Guardado"];
        string[] glyphs =
        [
            "M4,5 H20 V19 H4 Z M4,9 H20 M9,9 V19",
            "M4,19 L10,5 L16,19 M6,15 H14 M18,10 H21 V19",
            "M4,8 L12,4 L20,8 V17 L12,21 L4,17 Z M4,8 L12,12 L20,8 M12,12 V21",
            "M3,5 H21 V19 H3 Z M10,5 V19 M13,10 H18 M13,14 H18",
            "M3,7 H10 L12,9 H21 V19 H3 Z M7,13 H17",
        ];
        string[] fills =
        [
            "M4,5 H20 V9 H4 Z", "M6,15 L10,5 L14,15 Z", "M4,8 L12,12 L20,8 L12,4 Z",
            "M3,5 H10 V19 H3 Z", "M3,9 H21 V19 H3 Z",
        ];
        string[] roles = ["Blue", "Violet", "Amber", "Blue", "Green"];
        for (var index = 0; index < sections.Length; index++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var version = new ContentControl
            {
                ContentTemplate = (DataTemplate)icons["DuotoneIcon24Template"],
                IsTabStop = false,
            };
            var icon = new DuotoneIcon(18, glyphs[index], fills[index], SecondaryBrush(roles[index], false));
            version.Content = icon;
            version.ActualThemeChanged += (_, _) => version.Content = icon with
            {
                SecondaryBrush = SecondaryBrush(roles[(int)version.Tag], version.ActualTheme == ElementTheme.Dark),
            };
            version.Tag = index;
            row.Children.Add(version);
            row.Children.Add(new TextBlock { Text = sections[index], VerticalAlignment = VerticalAlignment.Center });
            var item = new NavigationViewItem { Content = row, Tag = index };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, sections[index]);
            navigation.MenuItems.Add(item);
        }

        status.Margin = new Thickness(20, 8, 20, 10);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(status,
            Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(navigation, 1);
        root.Children.Add(navigation);
        Grid.SetRow(status, 2);
        root.Children.Add(status);
        Content = root;

        navigation.SelectionChanged += (_, args) =>
        {
            if (args.SelectedItem is NavigationViewItem { Tag: int index })
            {
                if (!pages.TryGetValue(index, out var page))
                {
                    pages[index] = page = buildPage(index);
                }
                navigation.Header = sections[index];
                navigation.Content = new ScrollViewer
                {
                    Content = page, Padding = new Thickness(20, 8, 24, 20),
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                };
            }
        };
        navigation.SelectedItem = navigation.MenuItems[0];
    }

    private Brush SecondaryBrush(string role, bool dark)
    {
        var theme = (ResourceDictionary)icons.ThemeDictionaries[dark ? "Dark" : "Light"];
        return (Brush)theme["Duotone" + role];
    }

    internal void ApplyTheme(bool dark, Windows.UI.Color chrome)
    {
        root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        root.Background = new SolidColorBrush(chrome);
    }

    internal void ShowStatus(string? message) => status.Text = message ?? "";

    public sealed record DuotoneIcon(double Size, string PrimaryGeometry, string SecondaryGeometry, Brush SecondaryBrush);
}
