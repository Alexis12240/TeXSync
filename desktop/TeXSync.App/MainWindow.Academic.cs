using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;
using Windows.Storage.Streams;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private bool CanInsert()
    {
        if (!showExample)
        {
            return true;
        }
        FileStatus.Text = "Crea o abre un documento para añadir contenido.";
        return false;
    }

    private async void OnInsertSection(object sender, RoutedEventArgs args)
    {
        if (!CanInsert())
        {
            return;
        }
        await RunFileOperation(async () =>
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

    private async void OnInsertFigure(object sender, RoutedEventArgs args)
    {
        if (!CanInsert())
        {
            return;
        }
        await RunFileOperation(async () =>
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

            var caption = new TextBox { Header = "Pie de figura", MaxLength = 240 };
            if (await ConfirmInsert("Insertar figura", caption))
            {
                var path = selected.Path;
                var captionText = caption.Text;
                await Task.Run(() => document.InsertFigure(preceding, path, captionText));
                await AcademicChanged("Figura insertada.");
                await SaveProjectAssets();
            }
        });
    }

    private async void OnInsertEquation(object sender, RoutedEventArgs args)
    {
        if (!CanInsert())
        {
            return;
        }
        await RunFileOperation(async () =>
        {
            var preceding = TextBeforeCaret();
            var expression = new TextBox
            {
                Header = "Expresión matemática",
                PlaceholderText = "Ejemplo: E = mc²",
                MaxLength = 240,
            };
            var form = new StackPanel { Spacing = 8 };
            var shape = new ComboBox
            {
                Header = "Tipo de ecuación",
                ItemsSource = new[] { "Expresión", "Fracción", "Raíz cuadrada" },
                SelectedIndex = 0,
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
                var button = new Button { Content = symbol, MinWidth = 32 };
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
            form.Children.Add(symbols);
            if (await ConfirmInsert("Insertar ecuación", form))
            {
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

    private async void OnInsertCitation(object sender, RoutedEventArgs args)
    {
        if (!CanInsert())
        {
            return;
        }
        await RunFileOperation(async () =>
        {
            var preceding = TextBeforeCaret();
            var form = new StackPanel { Spacing = 8 };
            var author = new TextBox { Header = "Autor", MaxLength = 160 };
            var title = new TextBox { Header = "Título", MaxLength = 240 };
            var year = new TextBox { Header = "Año", MaxLength = 4, InputScope = new Microsoft.UI.Xaml.Input.InputScope
            {
                Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Number) },
            } };
            form.Children.Add(author);
            form.Children.Add(title);
            form.Children.Add(year);
            if (await ConfirmInsert("Insertar cita bibliográfica", form))
            {
                document.InsertCitation(preceding, author.Text, title.Text, year.Text);
                await AcademicChanged("Cita insertada.");
            }
        });
    }

    private string TextBeforeCaret() => activeEditor is { Editor: var editor }
        ? editor.Text[..editor.SelectionStart]
        : LeftPane.Editor.Text;

    private async Task<bool> ConfirmInsert(string title, UIElement body)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
            Title = title,
            Content = body,
            PrimaryButtonText = "Insertar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
        };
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
        foreach (var pane in panes)
        {
            pane.FigureStamp = null;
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
