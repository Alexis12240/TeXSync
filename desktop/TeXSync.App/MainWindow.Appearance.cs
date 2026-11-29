using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private static readonly string[] WritingFonts = ["Georgia", "Cambria", "Segoe UI"];
    private static readonly string[] CodeFonts = ["Cascadia Mono", "Consolas", "Courier New"];
    private int writingFontIndex;
    private int codeFontIndex;
    private bool darkTheme;

    private async void OnAppearance(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var categories = new ListView
            {
                ItemsSource = new[] { "Apariencia", "Editor" },
                SelectionMode = ListViewSelectionMode.Single,
                SelectedIndex = 0,
                Padding = new Thickness(6),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(categories, "Categorías de configuración");
            var theme = SettingsChoice("Tema de TeXSync", ["Claro", "Oscuro"], darkTheme ? 1 : 0);
            var writing = SettingsChoice("Fuente del editor visual", WritingFonts, writingFontIndex);
            var code = SettingsChoice("Fuente del código", CodeFonts, codeFontIndex);
            var language = SettingsChoice("Idioma de corrección", ["Español", "Inglés"], reviewLanguage);
            var review = new ToggleSwitch
            {
                Header = "Revisión automática de LaTeX", IsOn = reviewEnabled,
                OnContent = "Activada", OffContent = "Desactivada",
            };
            language.IsEnabled = review.IsOn;
            review.Toggled += (_, _) => language.IsEnabled = review.IsOn;

            var appearance = new StackPanel { Spacing = 12 };
            appearance.Children.Add(Label("Apariencia", 19, ink, bold: true));
            appearance.Children.Add(theme);
            var editor = new StackPanel { Spacing = 12 };
            editor.Children.Add(Label("Editor", 19, ink, bold: true));
            editor.Children.Add(writing);
            editor.Children.Add(code);
            editor.Children.Add(Rule());
            editor.Children.Add(review);
            editor.Children.Add(language);
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TEXSYNC_TEXTIDOTE_JAR")))
            {
                editor.Children.Add(Label("El idioma se usa cuando TeXtidote está disponible.", 11, muted));
            }

            var menu = new Grid { Width = Math.Clamp(Root.ActualWidth - 100, 390, 620), MinHeight = 250 };
            menu.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            menu.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            menu.Children.Add(new Border
            {
                Child = categories, Background = chrome, BorderBrush = hairline,
                BorderThickness = new Thickness(0, 0, 1, 0),
            });
            var settingsBody = new ScrollViewer
            {
                Content = appearance, Padding = new Thickness(18, 4, 4, 4), MaxHeight = 380,
            };
            Grid.SetColumn(settingsBody, 1);
            menu.Children.Add(settingsBody);
            categories.SelectionChanged += (_, _) => settingsBody.Content = categories.SelectedIndex == 1 ? editor : appearance;

            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = "Configuración", Content = menu,
                PrimaryButtonText = "Aplicar", CloseButtonText = "Cancelar", DefaultButton = ContentDialogButton.Primary,
            };
            dialog.Resources["ContentDialogMaxWidth"] = 680d;
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            {
                writingFontIndex = writing.SelectedIndex;
                codeFontIndex = code.SelectedIndex;
                reviewEnabled = review.IsOn;
                reviewLanguage = language.SelectedIndex;
                foreach (var pane in panes)
                {
                    pane.Editor.FontFamily = new FontFamily(WritingFonts[writingFontIndex]);
                }
                ApplyWindowTheme(theme.SelectedIndex == 1);
            }
        });
    }

    private static ComboBox SettingsChoice(string header, string[] values, int selected) => new()
    {
        Header = header, ItemsSource = values, SelectedIndex = selected,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private void ApplyWindowTheme(bool dark)
    {
        darkTheme = dark;
        Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        var palette = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[dark ? "Dark" : "Light"];
        hairline.Color = ((SolidColorBrush)palette["WorkspaceHairline"]).Color;
        chrome.Color = ((SolidColorBrush)palette["WorkspaceChrome"]).Color;
        surface.Color = ((SolidColorBrush)palette["WorkspaceSurface"]).Color;
        ink.Color = ((SolidColorBrush)palette["WorkspaceInk"]).Color;
        muted.Color = ((SolidColorBrush)palette["WorkspaceMuted"]).Color;
        accent.Color = ((SolidColorBrush)palette["WorkspaceAccent"]).Color;
        selectedSurface.Color = ((SolidColorBrush)palette["WorkspaceSelected"]).Color;
        if (Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
        {
            var titleBar = AppWindow.TitleBar;
            titleBar.BackgroundColor = titleBar.ButtonBackgroundColor = chrome.Color;
            titleBar.ForegroundColor = titleBar.ButtonForegroundColor = ink.Color;
            titleBar.InactiveBackgroundColor = titleBar.ButtonInactiveBackgroundColor = chrome.Color;
            titleBar.InactiveForegroundColor = titleBar.ButtonInactiveForegroundColor = muted.Color;
            titleBar.ButtonHoverBackgroundColor = titleBar.ButtonPressedBackgroundColor = selectedSurface.Color;
            titleBar.ButtonHoverForegroundColor = titleBar.ButtonPressedForegroundColor = ink.Color;
        }
        foreach (var pane in panes)
        {
            pane.Code.FontFamily = pane.LineNumbers.FontFamily = new FontFamily(CodeFonts[codeFontIndex]);
            pane.LastColoredSource = null;
        }
        RefreshWorkspace();
    }
}
