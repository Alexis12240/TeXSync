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
    private bool darkCode;

    private async void OnAppearance(object sender, RoutedEventArgs args)
    {
        await RunFileOperation(async () =>
        {
            var form = new StackPanel { Spacing = 10 };
            var theme = new ComboBox
            {
                Header = "Tema del código", ItemsSource = new[] { "Claro", "Oscuro" }, SelectedIndex = darkCode ? 1 : 0,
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
                XamlRoot = Root.XamlRoot, Title = "Apariencia", Content = form,
                PrimaryButtonText = "Aplicar", CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closed)
            {
                writingFontIndex = writing.SelectedIndex;
                codeFontIndex = code.SelectedIndex;
                darkCode = theme.SelectedIndex == 1;
                foreach (var pane in panes)
                {
                    ApplyAppearance(pane);
                }
            }
        });
    }

    private void ApplyAppearance(DocumentPane pane)
    {
        pane.Editor.FontFamily = new FontFamily(WritingFonts[writingFontIndex]);
        var mono = new FontFamily(CodeFonts[codeFontIndex]);
        pane.Code.FontFamily = pane.LineNumbers.FontFamily = mono;
        pane.Code.RequestedTheme = darkCode ? ElementTheme.Dark : ElementTheme.Light;
        var background = darkCode ? Brush(27, 33, 43) : Brush(250, 251, 253);
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver",
                     "TextControlBackgroundFocused", "TextControlBackgroundDisabled" })
        {
            ((SolidColorBrush)pane.Code.Resources[key]).Color = background.Color;
        }
        pane.Code.Background = background;
        pane.LastColoredSource = null;
        if (pane.View == DocumentView.Latex)
        {
            ColorCode(pane, CodeText(pane));
        }
    }
}
