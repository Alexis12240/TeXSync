// SPDX-License-Identifier: Apache-2.0
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace TeXSync.App.Views;

internal enum WordRibbonTab { Home, Insert, Design, Layout, References, Review, View, Picture, Shape, Table }

public sealed partial class WordRibbonControl : UserControl
{
    private static readonly string[] Names = ["Inicio", "Insertar", "Diseño", "Disposición", "Referencias", "Revisar", "Vista",
        "Formato de imagen", "Formato de forma", "Diseño / Disposición de tabla"];
    private readonly Dictionary<WordRibbonTab, (ToggleButton Button, StackPanel Groups)> tabs = [];
    private readonly List<FrameworkElement> wordGroups = [];
    private WordRibbonTab selected;
    private bool collapsed;

    public WordRibbonControl()
    {
        InitializeComponent();
        var resources = Application.Current.Resources.MergedDictionaries.Single(item => item.ContainsKey("DuotoneIcon24Template"));
        foreach (var tab in Enum.GetValues<WordRibbonTab>())
        {
            var name = Names[(int)tab];
            var icon = new ContentControl { ContentTemplate = (DataTemplate)resources["DuotoneIcon24Template"] };
            var button = new ToggleButton
            {
                MinHeight = 29, Padding = new Thickness(6, 3, 6, 3), AllowFocusOnInteraction = false,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 5,
                    Children = { icon, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } },
                },
            };
            var path = (string)resources[$"WordIcon{tab}"];
            SetIcon();
            button.ActualThemeChanged += (_, _) => SetIcon();
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => Select(tab);
            var panel = tab switch
            {
                WordRibbonTab.Home => HomeGroups,
                WordRibbonTab.Insert => InsertGroups,
                _ => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 },
            };
            if (tab is not (WordRibbonTab.Home or WordRibbonTab.Insert)) Pages.Children.Add(panel);
            tabs.Add(tab, (button, panel));
            Tabs.Children.Add(button);
            button.Visibility = tab < WordRibbonTab.Picture ? Visibility.Visible : Visibility.Collapsed;

            void SetIcon()
            {
                var theme = (ResourceDictionary)resources.ThemeDictionaries[button.ActualTheme == ElementTheme.Dark ? "Dark" : "Light"];
                icon.Content = new SettingsWindow.DuotoneIcon(16, path, "M4,5 H20 V19 H4 Z", (Brush)theme[
                    tab >= WordRibbonTab.Picture ? "DuotoneViolet" : "DuotoneBlue"]);
            }
        }
        Fold.Click += (_, _) =>
        {
            collapsed = !collapsed;
            Present();
        };
        Present();
    }

    internal void SetWordMode(bool word)
    {
        foreach (var group in wordGroups) group.Visibility = word ? Visibility.Visible : Visibility.Collapsed;
        foreach (var tab in Enum.GetValues<WordRibbonTab>())
        {
            if (tab is WordRibbonTab.Home or WordRibbonTab.Insert) continue;
            if (!word || tab < WordRibbonTab.Picture)
                tabs[tab].Button.Visibility = word ? Visibility.Visible : Visibility.Collapsed;
        }
        if (!word && selected > WordRibbonTab.Insert) Select(WordRibbonTab.Home);
    }

    internal void SetContext(WordRibbonTab? context, bool activate = false)
    {
        foreach (var tab in new[] { WordRibbonTab.Picture, WordRibbonTab.Shape, WordRibbonTab.Table })
            tabs[tab].Button.Visibility = tab == context ? Visibility.Visible : Visibility.Collapsed;
        if (context.HasValue && activate) Select(context.Value);
        else if (selected >= WordRibbonTab.Picture && selected != context) Select(WordRibbonTab.Home);
    }

    internal void AddGroup(WordRibbonTab tab, string name, params FrameworkElement[] actions)
    {
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var control in actions) controls.Children.Add(control);
        var group = new StackPanel
        {
            Spacing = 3, Children = { new TextBlock { Text = name, FontSize = 11 }, controls },
        };
        tabs[tab].Groups.Children.Add(group);
        wordGroups.Add(group);
    }

    private void Select(WordRibbonTab tab)
    {
        selected = tab;
        collapsed = false;
        Present();
        Commands.ChangeView(0, null, null, disableAnimation: true);
        tabs[tab].Button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private void Present()
    {
        Commands.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        FoldIcon.Glyph = collapsed ? "\uE70D" : "\uE70E";
        AutomationProperties.SetName(Fold, collapsed ? "Expandir cinta" : "Contraer cinta");
        foreach (var (tab, (button, panel)) in tabs)
        {
            button.IsChecked = tab == selected;
            panel.Visibility = tab == selected ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
