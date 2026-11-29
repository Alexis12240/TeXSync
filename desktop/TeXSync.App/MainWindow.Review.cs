using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private string? chktexExecutable;
    private string? textidoteJar;
    private string? javaExecutable;
    private int reviewEngine;
    private int reviewLanguage;

    private async void OnReviewLatex(DocumentPane pane) => await RunFileOperation(async () =>
    {
        var source = CodeText(pane);
        var body = new StackPanel { Spacing = 8, MinWidth = 315, MaxWidth = 520 };
        var engine = new ComboBox
        {
            Header = "Herramienta", ItemsSource = new[] { "ChkTeX · sintaxis y puntuación", "TeXtidote · ortografía y gramática" },
            SelectedIndex = reviewEngine, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var language = new ComboBox
        {
            Header = "Idioma del texto", ItemsSource = new[] { "Español", "Inglés" }, SelectedIndex = reviewLanguage,
        };
        var executable = new Button();
        var jar = new Button();
        var feedback = Label("", 12, muted);
        var results = new ListView
        {
            IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None, MaxHeight = 235,
        };
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
            Title = "Revisión de LaTeX", Content = body,
            PrimaryButtonText = "Revisar", CloseButtonText = "Cerrar",
            DefaultButton = ContentDialogButton.Primary,
        };
        body.Children.Add(engine);
        body.Children.Add(language);
        body.Children.Add(jar);
        body.Children.Add(executable);
        body.Children.Add(feedback);
        body.Children.Add(results);
        var isGrammar = engine.SelectedIndex == 1;
        void RefreshChoices()
        {
            isGrammar = engine.SelectedIndex == 1;
            language.Visibility = jar.Visibility = VisibilityFor(isGrammar);
            var current = isGrammar ? javaExecutable : chktexExecutable;
            executable.Content = current is null ? (isGrammar ? "Elegir Java…" : "Elegir ChkTeX…")
                : DocumentFileName.DisplayName(current);
            jar.Content = textidoteJar is null ? "Elegir JAR de TeXtidote…" : DocumentFileName.DisplayName(textidoteJar);
            feedback.Text = isGrammar
                ? "Elige el JAR de TeXtidote. Si dejas Java sin seleccionar, se busca en PATH."
                : "Si dejas la ruta vacía, TeXSync busca ChkTeX en PATH y TinyTeX.";
            results.Items.Clear();
        }
        engine.SelectionChanged += (_, _) => RefreshChoices();
        language.SelectionChanged += (_, _) => results.Items.Clear();
        executable.Click += async (_, _) =>
        {
            var grammar = isGrammar;
            var path = await PickReviewFileAsync(".exe");
            if (path is not null && !closed)
            {
                if (grammar)
                {
                    javaExecutable = path;
                }
                else
                {
                    chktexExecutable = path;
                }
                RefreshChoices();
            }
        };
        jar.Click += async (_, _) =>
        {
            if (await PickReviewFileAsync(".jar") is { } path && !closed)
            {
                textidoteJar = path;
                RefreshChoices();
            }
        };
        LatexDiagnostic? selected = null;
        var running = false;
        dialog.Closing += (_, args) => args.Cancel = running;
        results.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is ListViewItem { Tag: LatexDiagnostic { Line: > 0 } diagnostic })
            {
                selected = diagnostic;
                dialog.Hide();
            }
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (isGrammar && textidoteJar is null)
            {
                feedback.Text = "Elige el JAR de TeXtidote para revisar la ortografía.";
                return;
            }
            var deferral = args.GetDeferral();
            running = true;
            reviewEngine = engine.SelectedIndex;
            reviewLanguage = language.SelectedIndex;
            var current = isGrammar ? javaExecutable : chktexExecutable;
            var package = isGrammar ? textidoteJar : null;
            var locale = reviewLanguage == 1 ? "en" : "es";
            engine.IsEnabled = language.IsEnabled = executable.IsEnabled = jar.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
            results.Items.Clear();
            feedback.Text = "Revisando el código…";
            try
            {
                var notices = await Task.Run(() => DocumentSession.ReviewLatexSource(source, current, package, locale));
                feedback.Text = notices.Count switch
                {
                    0 => "La herramienta no encontró avisos.",
                    500 => "Se muestran hasta 500 avisos. Elige uno para ir al código.",
                    _ => $"{notices.Count} avisos. Elige uno para ir al código.",
                };
                foreach (var notice in notices)
                {
                    var location = notice.Line == 0 ? "" : $"Línea {notice.Line}, columna {notice.Column} · ";
                    var rule = notice.Rule.Length == 0 ? "" : $"[{notice.Rule}] ";
                    results.Items.Add(new ListViewItem { Content = Label(location + rule + notice.Message, 12, ink), Tag = notice });
                }
            }
            catch (InvalidOperationException error)
            {
                feedback.Text = error.Message;
            }
            finally
            {
                engine.IsEnabled = language.IsEnabled = executable.IsEnabled = jar.IsEnabled = dialog.IsPrimaryButtonEnabled = true;
                running = false;
                deferral.Complete();
            }
        };
        RefreshChoices();
        await dialog.ShowAsync();
        if (!closed && selected is { } location && CodeText(pane) == source)
        {
            var start = 0;
            for (var row = 1u; row < location.Line; row++)
            {
                var next = source.IndexOf('\n', start);
                if (next < 0)
                {
                    return;
                }
                start = next + 1;
            }
            var end = source.IndexOf('\n', start);
            end = end < 0 ? source.Length : end;
            var column = Math.Clamp((long)location.Column - 1, 0, end - start);
            SelectCode(pane, start + (int)column, 0);
        }
    });

    private async Task<string?> PickReviewFileAsync(string extension)
    {
        var picker = new FileOpenPicker(AppWindow.Id);
        picker.FileTypeFilter.Add(extension);
        return (await picker.PickSingleFileAsync())?.Path;
    }
}
