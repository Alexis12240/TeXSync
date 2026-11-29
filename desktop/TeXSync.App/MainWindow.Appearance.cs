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
            var form = new StackPanel { Spacing = 10 };
            var theme = new ComboBox
            {
                Header = "Tema de TeXSync", ItemsSource = new[] { "Claro", "Oscuro" }, SelectedIndex = darkTheme ? 1 : 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var writing = new ComboBox
            {
                Header = "Fuente del editor visual", ItemsSource = WritingFonts, SelectedIndex = writingFontIndex,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var code = new ComboBox
            {
                Header = "Fuente del código", ItemsSource = CodeFonts, SelectedIndex = codeFontIndex,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            form.Children.Add(theme);
            form.Children.Add(writing);
            form.Children.Add(code);
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = "Apariencia", Content = form,
                PrimaryButtonText = "Aplicar", CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            {
                writingFontIndex = writing.SelectedIndex;
                codeFontIndex = code.SelectedIndex;
                foreach (var pane in panes)
                {
                    pane.Editor.FontFamily = new FontFamily(WritingFonts[writingFontIndex]);
                }
                ApplyWindowTheme(theme.SelectedIndex == 1);
            }
        });
    }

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
