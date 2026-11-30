using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;
using TeXSync.Core.Services;
using Windows.Storage.Streams;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private bool CanInsert(bool supportedInSource = false)
    {
        if (!showExample && (!externalLatex || supportedInSource))
        {
            return true;
        }
        FileStatus.Text = externalLatex ? "Añade el contenido en el código del proyecto LaTeX."
            : "Crea o abre un documento para añadir contenido.";
        return false;
    }

    private void OnInsertSection(object sender, RoutedEventArgs args)
    {
        if (!CanInsert())
        {
            return;
        }
        _ = RunFileOperation(async () =>
        {
            var heading = new TextBox { Header = "Título de la sección", MaxLength = 140 };
            if (await ConfirmInsert("Nueva sección", heading) && heading.Text.Trim() is { Length: > 0 } title)
            {
                var editor = activeEditor?.Editor ?? LeftPane.Editor;
                var caret = activeEditor is null ? editor.Text.Length : editor.SelectionStart;
                var separator = caret == 0 ? "" : "\n\n";
                var text = editor.Text.Insert(caret, $"{separator}{title}\n\n");
                document.SetText(text);
                MarkProjectChanged();
                UpdateEditors(text);
                RefreshPanelsAfterEdit();
                FileStatus.Text = "Título añadido al texto.";
            }
        });
    }

    private void OnInsertFigure(object sender, RoutedEventArgs args)
    {
        if (!CanInsert(supportedInSource: true))
        {
            return;
        }
        _ = RunFileOperation(async () =>
        {
            var preceding = TextBeforeCaret();
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            var selected = await picker.PickSingleFileAsync();
            if (closed || selected is null)
            {
                return;
            }

            var defaults = settings.Figures;
            var includeCaption = new CheckBox { Content = "Incluir pie de figura", IsChecked = defaults.IncludeCaptionByDefault };
            var caption = new TextBox { Header = "Pie de figura", MaxLength = 240,
                Visibility = VisibilityFor(includeCaption.IsChecked == true) };
            includeCaption.Checked += (_, _) => caption.Visibility = Visibility.Visible;
            includeCaption.Unchecked += (_, _) => caption.Visibility = Visibility.Collapsed;
            var form = new StackPanel { Spacing = 8, Children = { includeCaption, caption } };
            if (!await ConfirmInsert("Insertar figura", form))
            {
                return;
            }

            var captionText = includeCaption.IsChecked == true ? caption.Text : "";
            var root = SettingsService.FindProjectRoot(projectPath);
            if (externalLatex && latexDraft is { } source)
            {
                if (root is null)
                {
                    FileStatus.Text = "Guarda el proyecto para preparar sus figuras.";
                    if (!await SaveProjectAsync(choosePath: false) || closed)
                    {
                        return;
                    }
                    root = SettingsService.FindProjectRoot(projectPath);
                }
                if (root is null)
                {
                    return;
                }
                if (!SettingsService.HasMetadataDirectoryAvailable(projectPath))
                {
                    await Task.Run(() => document.SaveProject(root, workingTitle, externalSource: source, resources: externalResources));
                }
                var externalAsset = await assetStaging.StageAsync(root, selected.Path);
                var offset = ExternalInsertOffset(source);
                var updated = await Task.Run(() => document.InsertLatexFigure(source, offset, externalAsset.FullPath,
                    externalAsset.FileName, captionText, defaults));
                if (!closed)
                {
                    externalResources = root;
                    UpdateExternalDraft(source, updated, "Figura insertada.");
                }
                return;
            }

            var useProjectStaging = root is not null && SettingsService.HasMetadataDirectoryAvailable(projectPath);
            var localAsset = useProjectStaging
                ? await assetStaging.StageAsync(root!, selected.Path)
                : await assetStaging.StageDraftAsync(selected.Path);
            await Task.Run(() => document.InsertFigure(preceding, localAsset.FullPath, localAsset.FileName, captionText, defaults));
            await AcademicChanged("Figura insertada.");
            await RevealInsertedFigure();
            await SaveProjectAssets();
            if (!useProjectStaging && root is not null && !closed)
            {
                await assetStaging.StageAsync(root, localAsset.FullPath);
            }
        });
    }

    private void OnInsertEquation(object sender, RoutedEventArgs args)
    {
        if (!CanInsert(supportedInSource: true))
        {
            return;
        }
        _ = RunFileOperation(async () =>
        {
            var preceding = TextBeforeCaret();
            var expression = new TextBox
            {
                Header = "Expresión matemática",
                PlaceholderText = "Ejemplo: E = mc²",
                MaxLength = 240,
            };
            var form = new StackPanel { Spacing = 12 };
            var shape = new ComboBox
            {
                Header = "Tipo de ecuación",
                ItemsSource = new[] { "Expresión", "Fracción", "Raíz cuadrada" },
                SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var denominator = new TextBox { Header = "Denominador", MaxLength = 240, Visibility = Visibility.Collapsed };
            shape.SelectionChanged += (_, _) =>
            {
                expression.Header = shape.SelectedIndex switch
                {
                    1 => "Numerador",
                    2 => "Radicando",
                    _ => "Expresión matemática",
                };
                denominator.Visibility = shape.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            };
            form.Children.Add(shape);
            form.Children.Add(expression);
            form.Children.Add(denominator);
            var activeField = expression;
            expression.GotFocus += (_, _) => activeField = expression;
            denominator.GotFocus += (_, _) => activeField = denominator;
            var symbols = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var symbol in new[] { "²", "³", "₁", "π", "θ", "∑", "∫", "≤" })
            {
                var button = new Button { Content = symbol, MinWidth = 32, AllowFocusOnInteraction = false };
                button.Click += (_, _) =>
                {
                    var field = activeField.Visibility == Visibility.Visible ? activeField : expression;
                    var position = field.SelectionStart;
                    field.SelectedText = symbol;
                    field.Select(Math.Min(position + symbol.Length, field.Text.Length), 0);
                    field.Focus(FocusState.Programmatic);
                };
                symbols.Children.Add(button);
            }
            form.Children.Add(Label("Símbolos", 12, muted, bold: true));
            form.Children.Add(new ScrollViewer { Content = symbols, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
            var example = new StackPanel { Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center };
            var numeratorPreview = Label("", 20, ink, serif: true);
            var denominatorPreview = Label("", 20, ink, serif: true);
            numeratorPreview.TextAlignment = denominatorPreview.TextAlignment = TextAlignment.Center;
            var fractionRule = new Border { Background = ink, Height = 1 };
            example.Children.Add(numeratorPreview);
            example.Children.Add(fractionRule);
            example.Children.Add(denominatorPreview);
            var layout = InsertLayout(form, InsertPreview("Vista previa", example));

            void UpdateEquationPreview()
            {
                var fraction = shape.SelectedIndex == 1;
                expression.PlaceholderText = shape.SelectedIndex switch { 1 => "a + b", 2 => "x + 1", _ => "E = mc²" };
                denominator.PlaceholderText = "2";
                fractionRule.Visibility = denominatorPreview.Visibility = VisibilityFor(fraction);
                var value = expression.Text.Length == 0 ? expression.PlaceholderText : expression.Text;
                numeratorPreview.Text = shape.SelectedIndex == 2 ? $"√({value})" : value;
                denominatorPreview.Text = denominator.Text.Length == 0 ? "2" : denominator.Text;
            }

            UpdateEquationPreview();
            shape.SelectionChanged += (_, _) => UpdateEquationPreview();
            expression.TextChanged += (_, _) => UpdateEquationPreview();
            denominator.TextChanged += (_, _) => UpdateEquationPreview();
            if (await ConfirmInsert("Insertar ecuación", layout,
                () => !string.IsNullOrWhiteSpace(expression.Text) &&
                    (shape.SelectedIndex != 1 || !string.IsNullOrWhiteSpace(denominator.Text)), expression, denominator, shape))
            {
                if (externalLatex && latexDraft is { } source)
                {
                    var updated = document.InsertLatexEquation(source, ExternalInsertOffset(source),
                        expression.Text, shape.SelectedIndex == 1 ? denominator.Text : null, shape.SelectedIndex == 2);
                    UpdateExternalDraft(source, updated, "Ecuación insertada en LaTeX.");
                    return;
                }
                switch (shape.SelectedIndex)
                {
                    case 1:
                        document.InsertFraction(preceding, expression.Text, denominator.Text);
                        break;
                    case 2:
                        document.InsertSquareRoot(preceding, expression.Text);
                        break;
                    default:
                        document.InsertEquation(preceding, expression.Text);
                        break;
                }
                await AcademicChanged("Ecuación insertada.");
            }
        });
    }

    private void OnInsertCitation(object sender, RoutedEventArgs args)
    {
        if (!CanInsert(supportedInSource: true))
        {
            return;
        }
        _ = RunFileOperation(async () =>
        {
            var preceding = TextBeforeCaret();
            var form = new StackPanel { Spacing = 12 };
            var author = new TextBox { Header = "Autores", PlaceholderText = "Apellido, N. y Apellido, N.", MaxLength = 240 };
            var title = new TextBox { Header = "Título", MaxLength = 240 };
            var year = new TextBox { Header = "Año", MaxLength = 4, InputScope = new Microsoft.UI.Xaml.Input.InputScope
            {
                Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Number) },
            } };
            var publication = new TextBox { Header = "Revista, editorial o sitio (opcional)", MaxLength = 240 };
            var identifier = new TextBox { Header = "DOI o URL (opcional)", PlaceholderText = "https://doi.org/…", MaxLength = 240 };
            form.Children.Add(author);
            form.Children.Add(title);
            form.Children.Add(year);
            var optional = new StackPanel { Spacing = 12 };
            optional.Children.Add(publication);
            optional.Children.Add(identifier);
            form.Children.Add(new Expander { Header = "Datos de publicación", Content = optional,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
            var preview = Label("", 13, ink, serif: true);
            var layout = InsertLayout(form, InsertPreview("Vista previa de la referencia", preview));
            var fields = new[] { author, title, year, publication, identifier };
            void UpdateCitationPreview() =>
                preview.Text = $"{(author.Text.Trim() is { Length: > 0 } name ? name.TrimEnd('.') : "Autor")}. " +
                    $"({(year.Text.Length == 4 ? year.Text : "año")}). " +
                    $"{(title.Text.Trim() is { Length: > 0 } work ? work : "Título")}." +
                    string.Concat(new[] { publication.Text, identifier.Text }.Where(text => !string.IsNullOrWhiteSpace(text))
                        .Select(text => $" {text.Trim()}"));
            UpdateCitationPreview();
            foreach (var field in fields)
            {
                field.TextChanged += (_, _) => UpdateCitationPreview();
            }
            if (await ConfirmInsert("Insertar cita bibliográfica", layout,
                () => !string.IsNullOrWhiteSpace(author.Text) && !string.IsNullOrWhiteSpace(title.Text) &&
                    year.Text.Length == 4 && year.Text.All(char.IsAsciiDigit), fields))
            {
                if (externalLatex && latexDraft is { } source)
                {
                    var updated = document.InsertLatexCitation(source, ExternalInsertOffset(source),
                        author.Text, title.Text, year.Text, publication.Text, identifier.Text);
                    UpdateExternalDraft(source, updated, "Cita insertada en LaTeX.");
                    return;
                }
                document.InsertCitation(preceding, author.Text, title.Text, year.Text, publication.Text, identifier.Text);
                await AcademicChanged("Cita insertada.");
            }
        });
    }

    private uint ExternalInsertOffset(string source)
    {
        var pane = panes.FirstOrDefault(pane => pane.View == DocumentView.Latex && pane.Visibility == Visibility.Visible);
        if (pane is not null && textFocus == pane && CodeText(pane) == source)
        {
            var position = Math.Clamp(pane.Code.Document.Selection.EndPosition, 0, source.Length);
            return (uint)Encoding.UTF8.GetByteCount(source.AsSpan(0, position));
        }
        if (compiledSelection is { } selected && selected.Source == source &&
            SourceLineRange(source, selected.Line) is { } line)
        {
            var text = source.AsSpan(line.Start, line.Length).TrimEnd();
            if (!text.ContainsAny('\\', '%', '$'))
            {
                return (uint)Encoding.UTF8.GetByteCount(source.AsSpan(0, line.Start + text.Length));
            }
        }
        return uint.MaxValue;
    }

    private void UpdateExternalDraft(string before, string updated, string status, bool inlineEdit = false)
    {
        if (!inlineEdit)
        {
            RememberCode(codeUndo, before);
            codeRedo.Clear();
        }
        lastCodeWriter = null;
        latexDraft = updated;
        foreach (var pane in panes.Where(pane => pane.View == DocumentView.Latex))
        {
            SetCodeText(pane, updated);
        }
        RenderNavigation();
        if (inlineEdit)
        {
            UpdateProjectStatus();
        }
        else
        {
            MarkProjectChanged();
            ScheduleLatexReview();
            ScheduleLatexSync();
        }
        FileStatus.Text = status;
    }

    private string TextBeforeCaret()
    {
        if (previewInsertPoint is { } point && textFocus == point.Pane &&
            point.Pane.View is DocumentView.Word or DocumentView.Pdf or DocumentView.PowerPoint)
        {
            var bytes = Encoding.UTF8.GetBytes(document.Render(640).Text);
            if (point.Position <= bytes.Length)
            {
                return Encoding.UTF8.GetString(bytes.AsSpan(0, (int)point.Position));
            }
        }
        return activeEditor is { Editor: var editor } ? editor.Text[..editor.SelectionStart] : LeftPane.Editor.Text;
    }

    private async Task<bool> ConfirmInsert(string title, UIElement body, Func<bool>? ready = null,
        params Control[] inputs)
    {
        var dialog = CreateInsertDialog(title, body);
        if (ready is not null)
        {
            dialog.IsPrimaryButtonEnabled = ready();
            foreach (var input in inputs)
            {
                if (input is TextBox text)
                {
                    text.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = ready();
                }
                else if (input is ComboBox choices)
                {
                    choices.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = ready();
                }
            }
        }
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !closed;
    }

    private async Task AcademicChanged(string status, bool reuseThumbnails = false)
    {
        if (closed)
        {
            return;
        }
        FileStatus.Text = status;
        MarkProjectChanged();
        presentation = null;
        await RefreshAcademicList(reuseThumbnails);
        if (!closed)
        {
            RefreshWorkspace();
        }
    }

    private async Task RefreshAcademicList(bool reuseThumbnails = false)
    {
        academicElements = document.ReadAcademicElements();
        academicCount = academicElements.Count;
        if (!reuseThumbnails)
        {
            thumbnails.Clear();
        }
        for (var index = 0; index < academicCount && !closed; index++)
        {
            if (!thumbnails.ContainsKey(index) && academicElements[index] is AcademicElement.Figure image)
            {
                var thumbnail = new BitmapImage { DecodePixelWidth = 320 };
                try
                {
                    using var stream = new InMemoryRandomAccessStream();
                    using var writer = new DataWriter(stream);
                    writer.WriteBytes(image.Image);
                    await writer.StoreAsync();
                    writer.DetachStream();
                    stream.Seek(0);
                    await thumbnail.SetSourceAsync(stream);
                    thumbnails[index] = thumbnail;
                }
                catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException)
                {
                    FileStatus.Text = "No se pudo mostrar la miniatura de una figura.";
                }
            }
        }
        if (closed)
        {
            return;
        }
        foreach (var pane in panes)
        {
            pane.EditorBlocks.Children.Clear();
            pane.EditorBlocksView.Visibility = VisibilityFor(academicCount > 0);
            for (var index = 0; index < academicCount; index++)
            {
                pane.EditorBlocks.Children.Add(AcademicCard(index, 1, allowRemove: true));
            }
        }
    }
}
