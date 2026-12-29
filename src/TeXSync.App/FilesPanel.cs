using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TeXSync.Model;
using TeXSync.Rendering;
using Border = Avalonia.Controls.Border;
using Image = Avalonia.Controls.Image;

namespace TeXSync.App;

/// <summary>Qué clase de archivo es, para saber qué se puede hacer con él.</summary>
internal enum FileKind
{
    /// <summary>El documento abierto.</summary>
    Main,
    Folder,
    Image,

    /// <summary>Se lee y se cambia como texto: bibliografías, clases, otros <c>.tex</c>.</summary>
    Text,

    /// <summary>Lo abre TeXSync en otra ventana.</summary>
    Document,
    Other,
}

/// <summary>Una fila del gestor de archivos.</summary>
/// <param name="Name">Lo que se enseña.</param>
/// <param name="Relative">Su ruta desde la carpeta del documento, con barras <c>/</c>; vacía si no es un archivo.</param>
/// <param name="Path">Dónde está; <c>null</c> si es una imagen que va dentro del documento.</param>
/// <param name="Load">Lee su contenido.</param>
internal sealed record FileEntry(FileKind Kind, string Name, string Relative, string? Path, long Size, int Depth, Func<byte[]>? Load)
{
    private static readonly Dictionary<string, string> Pictures = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".bmp"] = "image/bmp", [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml", [".tif"] = "image/tiff", [".tiff"] = "image/tiff", [".emf"] = "image/x-emf", [".wmf"] = "image/x-wmf", [".pdf"] = "application/pdf",
    };

    private static readonly string[] Texts = [".tex", ".bib", ".cls", ".sty", ".bst", ".bbl", ".clo", ".txt", ".md", ".csv", ".tikz", ".dat"];

    /// <summary>Lo que dejan los compiladores de LaTeX: no es de nadie y solo estorba.</summary>
    private static readonly string[] Leftovers = [".aux", ".log", ".out", ".toc", ".lof", ".lot", ".fls", ".gz", ".fdb_latexmk", ".blg", ".bcf", ".nav", ".snm", ".vrb", ".tmp", ".lock"];

    /// <summary>Cuándo se cambió, si es un archivo.</summary>
    public DateTime Written { get; init; }

    public string ContentType { get; init; } = Pictures.GetValueOrDefault(System.IO.Path.GetExtension(Name), "application/octet-stream");

    public bool IsPdf => Path is not null && Name.EndsWith(DocumentFile.Pdf, StringComparison.OrdinalIgnoreCase);

    /// <summary>La clase de un archivo por su extensión; <c>null</c> si no se enseña.</summary>
    /// <param name="latex">En un documento de LaTeX, un PDF es casi siempre una figura y otro <c>.tex</c>, una parte suya.</param>
    public static FileKind? KindOf(string name, bool latex)
    {
        var extension = System.IO.Path.GetExtension(name);
        return name.StartsWith('.') || name.StartsWith("~$", StringComparison.Ordinal) || Leftovers.Contains(extension, StringComparer.OrdinalIgnoreCase) ? null
            : extension.Equals(DocumentFile.Pdf, StringComparison.OrdinalIgnoreCase) ? latex ? FileKind.Image : FileKind.Document
            : Pictures.ContainsKey(extension) ? FileKind.Image
            : !latex && extension.Equals(DocumentFile.Latex, StringComparison.OrdinalIgnoreCase) ? FileKind.Document
            : Texts.Contains(extension, StringComparer.OrdinalIgnoreCase) ? FileKind.Text
            : ProjectFile.IsProject(name) || DocumentFile.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase) ? FileKind.Document
            : FileKind.Other;
    }

    /// <summary>La imagen, a lo sumo con ese ancho; <c>null</c> si no se puede dibujar. No necesita el hilo de la interfaz.</summary>
    /// <returns>La imagen y su tamaño de verdad.</returns>
    public (Bitmap Picture, PixelSize Size)? Draw(int width)
    {
        try
        {
            if (Kind != FileKind.Image || Load?.Invoke() is not { Length: > 0 } bytes)
            {
                return null;
            }

            var png = ContentType is "image/png" or "image/jpeg" or "image/bmp" or "image/gif" or "image/webp" ? bytes : TeXSync.Rendering.Pictures.ToPng(new Resource(ContentType, bytes));
            if (png is null)
            {
                return null;
            }

            var whole = new Bitmap(new MemoryStream(png));
            if (whole.PixelSize.Width <= width)
            {
                return (whole, whole.PixelSize);
            }

            var size = whole.PixelSize;
            whole.Dispose();
            return (Bitmap.DecodeToWidth(new MemoryStream(png), width), size);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or InvalidOperationException)
        {
            return null;
        }
    }

    public string SizeText => Size switch { < 1024 => $"{Size} B", < 1024 * 1024 => $"{Size / 1024} KB", _ => $"{Size / 1048576.0:0.0} MB" };
}

/// <summary>
/// El gestor de archivos, a la derecha: lo que lleva el proyecto o la carpeta del documento, con las imágenes a la vista. Un
/// clic enseña el archivo abajo y dos lo abren. Pide cada cambio a la ventana.
/// </summary>
internal sealed class FilesPanel : UserControl
{
    /// <summary>Las filas se crean al llegar a ellas: con cientos de archivos, hacerlas todas y leer sus imágenes detenía la ventana.</summary>
    private readonly ItemsControl _list = new() { Margin = new Thickness(6, 0, 6, 10), ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()) };

    private readonly Border _card = new() { Classes = { "fileCard" }, IsVisible = false };
    private readonly HashSet<string> _closed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button _add;
    private readonly TextBlock _place = new() { Classes = { "detail" }, Margin = new Thickness(16, 0, 12, 8), TextWrapping = TextWrapping.Wrap };
    private IReadOnlyList<FileEntry> _entries = [];
    private string? _picked;

    /// <summary>El archivo donde cayó el primer clic: si llega el segundo, es el que se abre.</summary>
    private FileEntry? _pressed;
    private bool _owned;

    public FilesPanel()
    {
        _add = SidePieces.Button("\ue89c", null, "Añadir archivos; también puedes arrastrarlos aquí", () => Add?.Invoke());
        var header = SidePieces.Header("Archivos", _add, SidePieces.Button("\ue5cd", null, "Cerrar", () => Close?.Invoke()));
        _list.ItemTemplate = new FuncDataTemplate<FileEntry>((entry, _) => entry is null ? null : entry.Kind == FileKind.Folder ? Folder(entry) : Row(entry));
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_place, Dock.Top);
        DockPanel.SetDock(_card, Dock.Bottom);
        Content = new DockPanel { Background = Brushes.Transparent, Children = { header, _place, _card, new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } } };
        // Al pulsar una fila a medio ver, la lista la traería entera y el botón se soltaría sobre otra: el clic se perdía.
        var pressing = false;
        AddHandler(PointerReleasedEvent, (_, _) => pressing = false, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => pressing = false, handledEventsToo: true);
        _list.AddHandler(RequestBringIntoViewEvent, (_, e) => e.Handled |= pressing);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            pressing = true;
            if (!e.Properties.IsLeftButtonPressed)
            {
                return;
            }

            // Cuenta dónde se pulsó, no dónde se soltó ni dónde cae el segundo clic: entre medias la lista puede rehacerse o moverse, y la
            // ficha del primer clic puede tapar la fila. Con DoubleTapped o el clic del botón, los dos se perdían.
            if (e.ClickCount % 2 != 0)
            {
                _pressed = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true)?.DataContext is FileEntry { Kind: not FileKind.Folder } entry ? entry : null;
            }
            else if (_pressed is { } twice)
            {
                e.Handled = true;
                Opened?.Invoke(twice);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = _add.IsVisible && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (_add.IsVisible && e.DataTransfer.TryGetFiles() is { } files)
            {
                Dropped?.Invoke([.. files.Select(f => f.TryGetLocalPath()).OfType<string>().Where(File.Exists)]);
            }
        });
    }

    public Action? Add { get; set; }

    public Action? Close { get; set; }

    public Action<IReadOnlyList<string>>? Dropped { get; set; }

    public Action<FileEntry>? Opened { get; set; }

    public Action<FileEntry>? Inserted { get; set; }

    public Action<FileEntry, string>? Renamed { get; set; }

    public Action<FileEntry>? Deleted { get; set; }

    /// <summary>Añade al clic derecho de un archivo dónde está y cómo copiarlo.</summary>
    public Action<Gallery, FileEntry>? FillPlaces { get; set; }

    /// <param name="place">De dónde son los archivos.</param>
    /// <param name="canAdd">Hay una carpeta donde ponerlos.</param>
    /// <param name="owned">La carpeta es del proyecto: se puede cambiar el nombre y eliminar.</param>
    public void Show(IReadOnlyList<FileEntry> entries, string place, bool canAdd, bool owned)
    {
        // La misma lista otra vez no se rehace: se perdería el clic que se esté dando en una fila.
        var same = owned == _owned && entries.Select(What).SequenceEqual(_entries.Select(What));
        (_entries, _owned) = (entries, owned);
        _place.Text = place;
        _add.IsVisible = canAdd;
        if (!same)
        {
            Fill();
        }

        if (_picked is not null && _entries.All(e => KeyOf(e) != _picked))
        {
            Pick(null);
        }
    }

    /// <summary>Lo que distingue a una fila. Una imagen de dentro del documento puede cambiar sin cambiar de nombre ni de tamaño: esa es siempre otra.</summary>
    private static (FileKind, string, string, string?, long, int, DateTime, object?) What(FileEntry entry) =>
        (entry.Kind, entry.Name, entry.Relative, entry.Path, entry.Size, entry.Depth, entry.Written, entry.Path is null ? entry.Load : null);

    private static string KeyOf(FileEntry entry) => entry.Path ?? entry.Relative + "|" + entry.Name;

    private void Fill() => _list.ItemsSource = Shown().ToList();

    private Button Folder(FileEntry entry)
    {
        var open = !_closed.Contains(entry.Relative);
        var row = Line(entry, SidePieces.Icon(open ? "\ue2c8" : "\ue2c7", 20), null);
        AutomationProperties.SetName(row, $"Carpeta {entry.Name}, {(open ? "abierta" : "cerrada")}");
        row.Click += (_, _) =>
        {
            _ = _closed.Remove(entry.Relative) || _closed.Add(entry.Relative);
            Fill();
        };
        return row;
    }

    private Button Row(FileEntry entry)
    {
        Control face;
        if (entry.Kind == FileKind.Image)
        {
            var image = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            face = new Border { Classes = { "thumbnail" }, Child = image };
            _ = DrawAsync(image, entry, 96);
        }
        else
        {
            face = SidePieces.Icon(entry.Kind switch { FileKind.Main => "\ue873", FileKind.Text => entry.Name.EndsWith(".bib", StringComparison.OrdinalIgnoreCase) ? "\ue865" : "\ue86f", FileKind.Document => "\ue66d", _ => "\ue24d" }, 20);
        }

        var row = Line(entry, face, entry.Kind == FileKind.Main ? null : entry.SizeText);
        row.Classes.Set("picked", KeyOf(entry) == _picked);
        AutomationProperties.SetName(row, $"{entry.Name}, {entry.SizeText}");
        AutomationProperties.SetHelpText(row, "Intro lo abre");
        row.Click += (_, _) =>
        {
            Pick(entry);
            Dispatcher.UIThread.Post(() => row.BringIntoView(), DispatcherPriority.Background);
        };
        row.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Pick(entry);
                Opened?.Invoke(entry);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && Editable(entry))
            {
                Deleted?.Invoke(entry);
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        if (entry.Path is not null || Actions(entry).Any())
        {
            row.ContextFlyout = new GalleryFlyout(action => action(), menu => FillMenu(menu, entry)) { Placement = PlacementMode.Pointer };
        }

        return row;
    }

    /// <summary>El clic derecho de un archivo: qué es, con su imagen si lo es, y lo que se puede hacer con él.</summary>
    private void FillMenu(Gallery menu, FileEntry entry)
    {
        Control face;
        if (entry.Kind == FileKind.Image)
        {
            var image = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            face = new Border { Classes = { "picture" }, Width = 216, Height = 112, Padding = new Thickness(6), Child = image };
            _ = DrawAsync(image, entry, 432);
        }
        else
        {
            face = new Panel { Width = 216 };
        }

        menu.Add(new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(6, 4, 6, 6),
            Children =
            {
                face,
                new TextBlock { Text = entry.Name, MaxWidth = 216, HorizontalAlignment = HorizontalAlignment.Left, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Classes = { "detail" }, Text = entry.Kind == FileKind.Main ? "El documento abierto" : entry.SizeText, FontSize = 12 },
            },
        });
        if (Actions(entry).Any())
        {
            menu.Rule();
        }

        foreach (var (icon, name, act) in Actions(entry))
        {
            menu.Command(icon, name, act);
        }

        FillPlaces?.Invoke(menu, entry);
    }

    private static Button Line(FileEntry entry, Control face, string? detail)
    {
        var name = new TextBlock { Text = entry.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = entry.Kind == FileKind.Main ? FontWeight.SemiBold : FontWeight.Normal };
        var size = new TextBlock { Classes = { "detail" }, Text = detail, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(size, 2);
        var row = new Button
        {
            Classes = { "row" },
            MinHeight = 34,
            Margin = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8 + (entry.Depth * 16), 3, 8, 3),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new Grid { ColumnDefinitions = new ColumnDefinitions("28,*,Auto"), ColumnSpacing = 8, Children = { face, name, size } },
        };
        ToolTip.SetTip(row, entry.Relative.Length > 0 ? entry.Relative : entry.Name);
        return row;
    }

    private bool Editable(FileEntry entry) => _owned && entry is { Path: not null, Kind: not FileKind.Main and not FileKind.Folder };

    private IEnumerable<(string Icon, string Name, Action Do)> Actions(FileEntry entry)
    {
        if (entry is { Kind: FileKind.Image, IsPdf: true })
        {
            yield return ("\ue415", "Abrir al lado", () => Opened?.Invoke(entry));
            yield return ("\ue145", "Insertar como figura", () => Inserted?.Invoke(entry));
        }
        else if (entry.Kind == FileKind.Image)
        {
            yield return ("\ue145", "Insertar", () => Inserted?.Invoke(entry));
        }

        if (entry.Kind != FileKind.Other && entry is not { Kind: FileKind.Image, IsPdf: true })
        {
            yield return ("\ue89e", entry.Kind == FileKind.Main ? "Ir al documento" : "Abrir", () => Opened?.Invoke(entry));
        }

        if (entry is { Kind: FileKind.Document, IsPdf: true })
        {
            yield return ("\ue145", "Insertar sus páginas", () => Inserted?.Invoke(entry));
        }

        if (Editable(entry))
        {
            yield return ("\ue3c9", "Cambiar el nombre", () => StartRename(entry));
            yield return ("\ue872", "Eliminar del proyecto", () => Deleted?.Invoke(entry));
        }
    }

    /// <summary>Enseña un archivo abajo, con lo que se puede hacer con él.</summary>
    internal void Pick(FileEntry? entry)
    {
        _picked = entry is null ? null : KeyOf(entry);
        foreach (var row in _list.GetVisualDescendants().OfType<Button>())
        {
            row.Classes.Set("picked", row.DataContext is FileEntry { Kind: not FileKind.Folder } shown && KeyOf(shown) == _picked);
        }

        _card.IsVisible = entry is { Kind: not FileKind.Main };
        if (entry is null)
        {
            _card.Child = null;
            return;
        }

        var detail = new TextBlock { Classes = { "detail" }, Text = entry.SizeText, FontSize = 12 };
        var body = new StackPanel { Spacing = 8 };
        if (entry.Kind == FileKind.Image)
        {
            var image = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            var frame = new Border { Classes = { "picture" }, Height = 156, Padding = new Thickness(8), Cursor = new Cursor(StandardCursorType.Hand), Child = image };
            frame.Tapped += (_, _) => Opened?.Invoke(entry);
            body.Children.Add(frame);
            _ = DrawAsync(image, entry, 1200, size => detail.Text = $"{size.Width} × {size.Height}, {entry.SizeText}", () => frame.Child = new TextBlock { Classes = { "detail" }, Text = "Sin vista previa", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        }

        body.Children.Add(new StackPanel { Children = { new TextBlock { Text = entry.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, detail } });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 0, 0, 0) };
        foreach (var (icon, name, act) in Actions(entry))
        {
            actions.Children.Add(actions.Children.Count == 0 ? SidePieces.Button(icon, name, name, act) : SidePieces.Button(icon, null, name, act));
        }

        body.Children.Add(actions);
        _card.Child = body;
    }

    private IEnumerable<FileEntry> Shown()
    {
        var hidden = int.MaxValue;
        foreach (var entry in _entries)
        {
            if (entry.Depth <= hidden)
            {
                hidden = entry.Kind == FileKind.Folder && _closed.Contains(entry.Relative) ? entry.Depth : int.MaxValue;
                yield return entry;
            }
        }
    }

    private void StartRename(FileEntry entry)
    {
        Pick(entry);
        var box = new TextBox { Classes = { "note" }, Text = entry.Name };
        AutomationProperties.SetName(box, "Nombre del archivo");
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && box.Text?.Trim() is { Length: > 0 } name)
            {
                Renamed?.Invoke(entry, name);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Pick(entry);
                e.Handled = true;
            }
        };
        ((StackPanel)_card.Child!).Children.Add(box);
        box.AttachedToVisualTree += (_, _) => Focus();
        Focus();

        void Focus()
        {
            box.Focus();
            (box.SelectionStart, box.SelectionEnd) = (0, Path.GetFileNameWithoutExtension(entry.Name).Length);
        }
    }

    private static async Task DrawAsync(Image image, FileEntry entry, int width, Action<PixelSize>? drawn = null, Action? failed = null)
    {
        var picture = await Task.Run(() => entry.Draw(width));
        var bitmap = picture?.Picture;
        image.Source = bitmap;
        image.DetachedFromVisualTree += (_, _) =>
        {
            if (image.Source is not null)
            {
                image.Source = null;
                bitmap?.Dispose();
            }
        };
        if (picture is { Size: var size })
        {
            drawn?.Invoke(size);
        }
        else
        {
            failed?.Invoke();
        }
    }
}
