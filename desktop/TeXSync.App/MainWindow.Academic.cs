using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using TeXSync.Interop;
using Windows.Storage.Streams;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private async void OnInsertFigure(object sender, RoutedEventArgs args)
    {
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
            }
        });
    }

    private async void OnInsertEquation(object sender, RoutedEventArgs args)
    {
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

    private string TextBeforeCaret() => Editor.Text[..Editor.SelectionStart];

    private async Task<bool> ConfirmInsert(string title, UIElement body)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Editor.XamlRoot,
            Title = title,
            Content = body,
            PrimaryButtonText = "Insertar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && !closed;
    }

    private async Task AcademicChanged(string status)
    {
        if (closed)
        {
            return;
        }
        FileStatus.Text = status;
        RefreshLatexView();
        await RefreshAcademicList();
    }

    private async Task RefreshAcademicList()
    {
        AcademicContent.Items.Clear();
        var elements = document.ReadAcademicElements();
        PreviewHeader.Content = elements.Count == 0 ? "Vista previa PDF" : "Vista previa del texto";
        for (var index = 0; index < elements.Count && !closed; index++)
        {
            var element = elements[index];
            var card = new StackPanel { Spacing = 5, Margin = new Thickness(0, 3, 0, 10) };
            var (kind, description) = element switch
            {
                AcademicElement.Figure figure => ("Figura", figure.Caption),
                AcademicElement.Equation equation => ("Ecuación", equation.Expression),
                AcademicElement.Fraction fraction => ("Fracción", $"({fraction.Numerator}) / ({fraction.Denominator})"),
                AcademicElement.SquareRoot root => ("Raíz", $"√({root.Radicand})"),
                AcademicElement.Citation citation => ("Cita", $"{citation.Author} ({citation.Year}) · {citation.Title}"),
                _ => throw new InvalidOperationException("Elemento desconocido."),
            };
            card.Children.Add(new TextBlock { Text = kind, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            if (element is AcademicElement.Figure image)
            {
                var thumbnail = new BitmapImage { DecodePixelWidth = 160 };
                try
                {
                    using var stream = new InMemoryRandomAccessStream();
                    using var writer = new DataWriter(stream);
                    writer.WriteBytes(image.Image);
                    await writer.StoreAsync();
                    writer.DetachStream();
                    stream.Seek(0);
                    await thumbnail.SetSourceAsync(stream);
                    card.Children.Add(new Image { Source = thumbnail, MaxWidth = 160, MaxHeight = 95 });
                }
                catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.COMException)
                {
                    FileStatus.Text = "No se pudo mostrar la miniatura de una figura.";
                }
            }
            card.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
            var remove = new Button { Content = "Quitar", FontSize = 12 };
            var itemIndex = index;
            remove.Click += async (_, _) => await RunFileOperation(async () =>
            {
                document.RemoveAcademicElement(itemIndex);
                await AcademicChanged("Elemento quitado.");
            });
            card.Children.Add(remove);
            if (!closed)
            {
                AcademicContent.Items.Add(card);
            }
        }
    }
}
