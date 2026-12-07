using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Rectangle = Avalonia.Controls.Shapes.Rectangle;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TeXSync.Formats.Docx;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Ventana principal al estilo de Office: cinta con pestañas (Archivo, Inicio, Insertar, Vista), el documento
/// como páginas editables y una barra de estado. La cinta refleja el formato del cursor y lo aplica a la
/// selección; los cambios pasan siempre por el editor del documento.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly FilePickerFileType WordFiles = new("Documento de Word") { Patterns = ["*.docx"] };
    private static readonly FilePickerFileType ImageFiles = new("Imagen") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.bmp", "*.tif", "*.tiff"] };

    private static readonly double[] Sizes = [8, 9, 10, 10.5, 11, 12, 14, 16, 18, 20, 22, 24, 26, 28, 36, 48, 72];

    private string _name = string.Empty;

    /// <summary>Verdadero mientras la cinta se pone al día con el cursor: sus cambios no se aplican al texto.</summary>
    private bool _syncing;

    public MainWindow()
    {
        InitializeComponent();
        OpenButton.Click += OnOpen;
        SaveButton.Click += OnSave;
        ImageButton.Click += OnInsertImage;
        UndoButton.Click += (_, _) => Act(Pages.Undo);
        RedoButton.Click += (_, _) => Act(Pages.Redo);
        BoldButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Bold));
        ItalicButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Italic));
        UnderlineButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Underline));
        AlignLeftButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Left));
        AlignCenterButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Center));
        AlignRightButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Right));
        JustifyButton.Click += (_, _) => Act(() => Pages.SetAlignment(ParagraphAlignment.Justify));

        FontBox.ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        SizeBox.ItemsSource = Sizes.Select(Points).ToList();

        // Al escribir con la lista abierta se busca en ella: se aplica al cerrarla (Intro o clic), no con cada letra.
        FontBox.SelectionChanged += (_, _) => ApplyFont();
        SizeBox.SelectionChanged += (_, _) => ApplySize();
        foreach (var box in new[] { FontBox, SizeBox })
        {
            box.DropDownOpened += (_, _) => box.Focus();
            box.DropDownClosed += (_, _) =>
            {
                ApplyFont();
                ApplySize();
                Pages.Focus();
            };
        }

        foreach (var theme in AppTheme.All)
        {
            ThemeButtons.Children.Add(ThemeButton(theme));
        }

        Pages.DocumentChanged += (_, _) =>
        {
            ShowStatus();
            SyncRibbon();
        };
        Pages.SelectionChanged += (_, _) => SyncRibbon();
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.O, KeyModifiers.Control), Command = new Command(() => OnOpen(null, new RoutedEventArgs())) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.S, KeyModifiers.Control | KeyModifiers.Shift), Command = new Command(() => OnSave(null, new RoutedEventArgs())) });
        SyncRibbon();
    }

    private void ApplyFont()
    {
        if (!_syncing && !FontBox.IsDropDownOpen && FontBox.SelectedItem is string font && font != FontBox.PlaceholderText)
        {
            Act(() => Pages.SetFont(font));
        }
    }

    private void ApplySize()
    {
        if (!_syncing && !SizeBox.IsDropDownOpen && SizeBox.SelectedItem is string size && size != SizeBox.PlaceholderText
            && double.TryParse(size, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var points))
        {
            Act(() => Pages.SetSize(points));
        }
    }

    private static string Points(double size) => size.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Ejecuta una orden de la cinta y devuelve el foco al documento para seguir escribiendo.</summary>
    private void Act(Action action)
    {
        action();
        Pages.Focus();
        SyncRibbon();
    }

    /// <summary>Pone la cinta al día con el formato del cursor: tipo y tamaño de letra, estilo y alineación.</summary>
    private void SyncRibbon()
    {
        _syncing = true;
        try
        {
            var hasDocument = Pages.Document is not null;
            foreach (var control in new Control[] { UndoButton, RedoButton, FontBox, SizeBox, BoldButton, ItalicButton, UnderlineButton, AlignLeftButton, AlignCenterButton, AlignRightButton, JustifyButton })
            {
                control.IsEnabled = hasDocument;
            }

            foreach (var button in StyleGallery.Children.OfType<ToggleButton>())
            {
                button.IsChecked = Equals(button.Tag, Pages.CurrentParagraphStyle?.Id);
            }

            UndoButton.IsEnabled = Pages.CanUndo;
            RedoButton.IsEnabled = Pages.CanRedo;
            if (Pages.CurrentFormat is not { } format || Pages.CurrentParagraphStyle is not { } style)
            {
                return;
            }

            var font = format.Font ?? style.FontFamily ?? "Times New Roman";
            var fonts = (List<string>)FontBox.ItemsSource!;
            FontBox.SelectedItem = fonts.Contains(font) ? font : null;
            FontBox.PlaceholderText = font;
            var size = Points(format.Size ?? style.FontSize);
            SizeBox.SelectedItem = ((List<string>)SizeBox.ItemsSource!).Contains(size) ? size : null;
            SizeBox.PlaceholderText = size;

            BoldButton.IsChecked = format.Bold || style.Bold;
            ItalicButton.IsChecked = format.Italic || style.Italic;
            UnderlineButton.IsChecked = format.Underline;
            var alignment = Pages.CurrentAlignment;
            AlignLeftButton.IsChecked = alignment is ParagraphAlignment.Left or null;
            AlignCenterButton.IsChecked = alignment == ParagraphAlignment.Center;
            AlignRightButton.IsChecked = alignment == ParagraphAlignment.Right;
            JustifyButton.IsChecked = alignment == ParagraphAlignment.Justify;
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>Galería de estilos del documento, cada uno con una muestra en su letra, como en Word.</summary>
    private void FillStyleGallery(StyleSheet styles)
    {
        StyleGallery.Children.Clear();
        foreach (var style in styles.Gallery())
        {
            var sample = new TextBlock
            {
                Text = "AaBbCc",
                FontFamily = new FontFamily(style.FontFamily ?? "Times New Roman"),
                FontSize = Math.Clamp(style.FontSize, 9, 18),
                FontWeight = style.Bold ? FontWeight.Bold : FontWeight.Normal,
                FontStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.None,
            };
            if (style.Color is { Length: 6 } color && Color.TryParse("#" + color, out var parsed))
            {
                sample.Foreground = new SolidColorBrush(parsed);
            }

            var name = StyleName(style);
            var button = new ToggleButton
            {
                Classes = { "ribbon", "style" },
                Tag = style.Id,
                Content = new StackPanel
                {
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        sample,
                        new TextBlock { Text = name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
            };
            ToolTip.SetTip(button, name);
            button.Click += (_, _) => Act(() => Pages.SetStyle(style.Id));
            StyleGallery.Children.Add(button);
        }
    }

    /// <summary>Nombre en español de los estilos integrados de Word, que el archivo guarda en inglés.</summary>
    private static string StyleName(ParagraphStyle style)
    {
        var name = style.Name ?? style.Id ?? "Normal";
        return name.ToLowerInvariant() switch
        {
            "normal" => "Normal",
            "title" => "Título",
            "subtitle" => "Subtítulo",
            "quote" => "Cita",
            "intense quote" => "Cita destacada",
            "no spacing" => "Sin espaciado",
            "list paragraph" => "Párrafo de lista",
            "caption" => "Descripción",
            var heading when heading.StartsWith("heading ", StringComparison.Ordinal) => "Título " + heading[8..],
            _ => name,
        };
    }

    /// <summary>Botón de tema: una muestra con sus colores de cabecera, cinta y fondo, y su nombre.</summary>
    private static Button ThemeButton(AppTheme theme)
    {
        static Rectangle Swatch(Color color, double height) => new() { Fill = new SolidColorBrush(color), Height = height, Width = 44 };
        var swatch = new Avalonia.Controls.Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Gray,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new StackPanel { Children = { Swatch(theme.Header, 10), Swatch(theme.Ribbon, 14), Swatch(theme.Canvas, 16) } },
        };
        var button = new Button
        {
            Classes = { "ribbon", "large" },
            Content = new StackPanel { Spacing = 4, Children = { swatch, new TextBlock { Text = theme.Name, Classes = { "label" } } } },
        };
        ToolTip.SetTip(button, $"Tema {theme.Name}");
        button.Click += (_, _) => theme.Apply(Application.Current!);
        return button;
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Abrir documento de Word",
            FileTypeFilter = [WordFiles],
        });
        if (files.Count == 0)
        {
            return;
        }

        try
        {
            await using var stream = await files[0].OpenReadAsync();
            Show(DocxFile.Load(stream), files[0].Name);
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or IOException)
        {
            Status.Text = $"No se pudo abrir: {exception.Message}";
        }
    }

    /// <summary>Abre un archivo pasado al iniciar (por ejemplo, con "Abrir con" desde el explorador).</summary>
    public void OpenPath(string path)
    {
        try
        {
            Show(DocxFile.Load(path), Path.GetFileName(path));
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or IOException)
        {
            Status.Text = $"No se pudo abrir: {exception.Message}";
        }
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (Pages.Document is not { } document)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Guardar como",
            DefaultExtension = "docx",
            FileTypeChoices = [WordFiles],
        });
        if (file is null)
        {
            return;
        }

        await using var stream = await file.OpenWriteAsync();
        DocxFile.Save(document, stream);
        Status.Text = $"Guardado: {file.Name}";
    }

    private async void OnInsertImage(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Insertar imagen",
            FileTypeFilter = [ImageFiles],
        });
        if (files.Count == 0)
        {
            return;
        }

        await using var stream = await files[0].OpenReadAsync();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        if (!Pages.InsertImage(buffer.ToArray(), files[0].Name))
        {
            Status.Text = $"No se pudo leer la imagen {files[0].Name}.";
        }
    }

    private void Show(Document document, string name)
    {
        _name = name;
        Pages.Document = document;
        SaveButton.IsEnabled = true;
        ImageButton.IsEnabled = true;
        FillStyleGallery(document.Styles);
        ShowStatus();
        SyncRibbon();
        Pages.Focus();
    }

    private void ShowStatus()
    {
        var edited = Pages.CanUndo ? " · modificado" : string.Empty;
        Status.Text = $"{_name}: {Pages.PageCount} páginas{edited}.";
    }

    /// <summary>Orden mínima para los atajos de teclado de la ventana.</summary>
    private sealed class Command(Action execute) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => execute();
    }
}
