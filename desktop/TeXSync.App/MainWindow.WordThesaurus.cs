// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Core.Services;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private async Task ShowWordSynonymsAsync(DocumentPane pane)
    {
        var field = previewInsertPoint?.Pane == pane && wordEditField is { } current ? current : pane.WordFirstField;
        if (field?.Tag is not WordRange range || Root.XamlRoot is null) return;
        var (start, length) = WordThesaurusService.FindTerm(field.Text, field.SelectionStart, field.SelectionLength);
        if (length is 0 or > 100 || field.Text.AsSpan(start, length).ContainsAny('\r', '\n', '\f'))
        {
            FileStatus.Text = "Coloca el cursor sobre una palabra o selecciona una expresión breve.";
            return;
        }

        var dictionary = WordThesaurusService.ForLanguage(pane.WordLanguage);
        if (dictionary is null)
        {
            FileStatus.Text = "El diccionario de sinónimos está disponible para español e inglés.";
            return;
        }

        var session = document;
        var term = field.Text.Substring(start, length);
        var left = range.Start + (uint)Encoding.UTF8.GetByteCount(WithLf(field.Text[..start]));
        var selection = new PdfTextSelection(session.Render(640).Revision, left, left + (uint)Encoding.UTF8.GetByteCount(term), term);
        var thesaurus = new WordThesaurusService();
        IReadOnlyList<string>? options;
        try
        {
            options = await thesaurus.FindAsync(dictionary, term);
            if (closed || session != document) return;
            if (options is null)
            {
                var notice = new StackPanel { Spacing = 8, Children =
                    { new TextBlock { Text = $"Descarga el diccionario de {dictionary.Name} para usarlo sin conexión.",
                        TextWrapping = TextWrapping.Wrap },
                      new HyperlinkButton { Content = "Origen y licencia del diccionario", NavigateUri = dictionary.Credits } } };
                var prompt = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Diccionario de sinónimos",
                    Content = notice, PrimaryButtonText = "Descargar", CloseButtonText = "Cancelar" };
                if (await prompt.ShowAsync() != ContentDialogResult.Primary || closed || session != document) return;
                FileStatus.Text = "Descargando diccionario de sinónimos…";
                await thesaurus.DownloadAsync(dictionary);
                options = await thesaurus.FindAsync(dictionary, term);
                if (closed || session != document) return;
                FileStatus.Text = "Diccionario de sinónimos listo.";
            }
        }
        catch (Exception error) when (WordThesaurusService.IsLoadError(error))
        {
            FileStatus.Text = "No se pudo cargar el diccionario de sinónimos. Inténtalo de nuevo.";
            return;
        }

        var choices = new ListView { ItemsSource = options, SelectionMode = ListViewSelectionMode.Single, MaxHeight = 280 };
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = $"Sinónimos de «{term}»", CloseButtonText = "Cerrar",
            Content = options is { Count: > 0 } ? choices : new TextBlock { Text = "No se encontraron sinónimos para esta expresión." },
            PrimaryButtonText = options is { Count: > 0 } && !field.IsReadOnly ? "Reemplazar" : "",
            IsPrimaryButtonEnabled = false,
        };
        choices.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = choices.SelectedItem is string;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || choices.SelectedItem is not string replacement ||
            closed || session != document || pane.View != DocumentView.Word || field.IsReadOnly || !CanStartPreviewEdit() ||
            session.Render(640).Revision != selection.Revision) return;

        var casing = CultureInfo.GetCultureInfo(dictionary.Name == "español" ? "es" : "en");
        if (term.All(ch => !char.IsLetter(ch) || char.IsUpper(ch)) && term.Any(char.IsLetter))
            replacement = replacement.ToUpper(casing);
        else if (char.IsUpper(term[0]) && replacement.Length != 0)
            replacement = char.ToUpper(replacement[0], casing) + replacement[1..];

        var edited = session.UpdatePdfText(selection, replacement);
        UpdateEditors(edited.Text);
        await AcademicChanged($"«{term}» reemplazado por «{replacement}».", reuseThumbnails: true);
    }
}
