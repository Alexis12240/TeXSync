using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TeXSync.Model;
using TeXSync.Rendering;
using TeXSync.Tex;
using Border = Avalonia.Controls.Border;

namespace TeXSync.App;

/// <summary>
/// Lo que se consulta al lado: una pestaña con lo que se ve de este documento y otra por cada archivo abierto, y cómo se trae
/// de ellos un trozo a lo que se escribe.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Un archivo abierto al lado. De un PDF, sus páginas; el documento, solo si se pide.</summary>
    private sealed class SideFile
    {
        public required string Name { get; init; }

        public string? Path { get; init; }

        public PdfView? Pdf { get; init; }

        public Document? Document { get; set; }

        /// <summary>Un PDF que se ve leído como documento.</summary>
        public bool AsDocument { get; set; }

        /// <summary>El bloque por el que se iba leyendo.</summary>
        public int? Place { get; set; }
    }

    private readonly List<SideFile> _references = [];

    /// <summary>El de la pestaña elegida, o el último que se consultó.</summary>
    private SideFile? _reference;

    /// <summary>El botón que aparece junto a lo que se selecciona al lado.</summary>
    private readonly Popup _bringBar = new() { Placement = PlacementMode.Pointer, VerticalOffset = 14, HorizontalOffset = 8, IsLightDismissEnabled = false, WindowManagerAddShadowHint = false };

    /// <summary>Lo seleccionado al lado se está arrastrando hasta las páginas.</summary>
    private bool _bringing;

    private void BuildSide()
    {
        AddSideButton.Flyout = Gallery(FillSideFiles);
        var button = new Button
        {
            Classes = { "primary", "bring" },
            Focusable = false,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { new TextBlock { Classes = { "icon" }, Text = "\ue5c4", FontSize = 18 }, new TextBlock { Text = "Traer a mi documento", VerticalAlignment = VerticalAlignment.Center } } },
        };
        AutomationProperties.SetName(button, "Traer a mi documento");
        ToolTip.SetTip(button, "Lo copia con su formato donde está el cursor de tu documento");
        button.Click += (_, _) => Bring();
        _bringBar.Child = new Border { Classes = { "selectionBar" }, Child = button };
        Desk.Children.Add(_bringBar);

        SideHost.AddHandler(PointerPressedEvent, (_, _) => _bringBar.IsOpen = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        SideHost.AddHandler(PointerWheelChangedEvent, (_, _) => _bringBar.IsOpen = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        SideHost.AddHandler(KeyDownEvent, (_, _) => _bringBar.IsOpen = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        SideHost.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_bringing)
            {
                _bringing = false;
                if (IsOver(Pages, e) && Pages.CaretToDrop())
                {
                    Bring();
                }
                else
                {
                    Pages.DropOver(null);
                }
            }
            else if (e.InitialPressMouseButton == MouseButton.Left)
            {
                // La selección se cierra al soltar: se mira después.
                Dispatcher.UIThread.Post(() => _bringBar.IsOpen = CanBring, DispatcherPriority.Input);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        SideHost.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_side.HoldsSelection && CanBring && OnScreen(Pages))
            {
                var inside = IsOver(Pages, e);
                _bringing |= inside;
                if (_bringing)
                {
                    Pages.DropOver(inside ? e : null);
                }
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => _bringBar.IsOpen = false;
        SideHeader.SizeChanged += (_, _) => FitSideTabs();
    }

    /// <summary>Si las pestañas no caben, la de este documento se queda en su icono mientras se mira otro archivo.</summary>
    private void FitSideTabs()
    {
        SideTabs.Classes.Set("tight", false);
        SideTabs.Measure(Size.Infinity);
        var buttons = SideHeader.Children.OfType<Button>().Append(AddSideButton).Where(b => b.IsVisible).Sum(b => b.DesiredSize.Width);
        SideTabs.Classes.Set("tight", SideHeader.Bounds.Width > 0 && SideTabs.DesiredSize.Width + buttons > SideHeader.Bounds.Width);

        // Medirlas aquí las deja al día, y lo que las contiene seguiría con el ancho de las de antes.
        for (Control? around = SideTabs; around is not null && around != SideHeader; around = around.GetVisualParent<Control>())
        {
            around.InvalidateMeasure();
        }

        Dispatcher.UIThread.Post(() => SideTabs.Children.FirstOrDefault(t => t.Classes.Contains("on"))?.BringIntoView(), DispatcherPriority.Background);
    }

    private static bool IsOver(Control view, PointerEventArgs e) => new Rect(view.Bounds.Size).Contains(e.GetPosition(view));

    // ---- Las pestañas ----

    /// <summary>Lo que se puede ver al lado de este mismo documento; de un PDF, nada.</summary>
    private List<(SideKind Kind, string Icon, string Name)> OwnSides()
    {
        var converted = Pages.Document?.Kind == DocumentKind.Presentation ? (SideKind.Converted, "\ue873", "Como páginas") : (SideKind.Converted, "\ue41b", "Como diapositivas");
        return _pdf is not null ? []
            : IsLatex ? [(SideKind.Page, "\ue873", "Páginas"), (SideKind.TexPdf, "\ue8f4", "Cómo queda en PDF"), converted]
            : [(SideKind.Page, "\ue8f4", "Cómo queda en PDF"), (SideKind.Code, "\ue86f", "Código LaTeX"), (SideKind.Apart, "\ue8f1", "Otra parte de este archivo"), converted];
    }

    private void FillSideTabs()
    {
        SideTabs.Children.Clear();
        _bringBar.IsOpen = false;
        var other = _sideKind is SideKind.Other or SideKind.OtherAsDocument;
        var own = OwnSides();
        if (own.Count > 0)
        {
            var shown = own.Find(o => o.Kind == (other ? OwnSide : _sideKind));
            var tab = SideTab(shown.Icon, shown.Name, !other, () => ChooseSide(shown.Kind), menu =>
            {
                menu.Title("De este documento");
                own.ForEach(o => menu.Command(o.Icon, o.Name, () => ChooseSide(o.Kind), chosen: o == shown));
            });
            tab.Classes.Add("own");
            SideTabs.Children.Add(tab);
        }

        foreach (var file in _references)
        {
            SideTabs.Children.Add(SideTab(file.Pdf is null ? "\ue873" : "\ue415", file.Name, other && file == _reference, () => ChooseSide(file), file.Pdf is null ? null : menu =>
            {
                menu.Command("\ue415", "Como es", () => ChooseSide(file, asDocument: false), chosen: !file.AsDocument);
                menu.Command("\ue873", "Como documento, para copiar con formato", () => ChooseSide(file, asDocument: true), chosen: file.AsDocument);
            }, () => CloseReference(file), file.Path));
        }

        LinkSidesButton.IsVisible = _pdf is null && _sideKind is SideKind.Code or SideKind.Page or SideKind.Converted;
        OpenSideButton.IsVisible = _sideKind == SideKind.TexPdf || (other && _reference?.Path is not null);
        FitSideTabs();
    }

    /// <summary>Lo de este documento a lo que se vuelve desde otro archivo.</summary>
    private SideKind OwnSide => IsLatex ? _texSide : _chosenSide;

    /// <param name="choices">Las otras formas de ver lo mismo: se abren al pulsar la pestaña ya elegida.</param>
    private Border SideTab(string icon, string name, bool on, Action choose, Action<Gallery>? choices, Action? close = null, string? path = null)
    {
        var face = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Children = { new TextBlock { Classes = { "icon" }, Text = icon }, new TextBlock { Classes = { "name" }, Text = name, MaxWidth = 210, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center } },
        };
        var button = new Button { Classes = { "name" }, Content = face };
        AutomationProperties.SetName(button, on ? name + ", elegida" : name);
        ToolTip.SetTip(button, path ?? name);
        if (path is not null)
        {
            button.ContextFlyout = AtPointer(new GalleryFlyout(action => action(), menu =>
            {
                menu.Title(name);
                FillPlaces(menu, path);
            }));
        }

        if (on && choices is not null)
        {
            face.Children.Add(new TextBlock { Classes = { "chevron" } });
            button.Flyout = Gallery(choices);
        }
        else if (!on)
        {
            button.Click += (_, _) => choose();
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { button } };
        if (close is not null)
        {
            var cross = new Button { Classes = { "close" }, Content = new TextBlock { Classes = { "icon" }, Text = "\ue5cd" } };
            AutomationProperties.SetName(cross, "Cerrar " + name);
            ToolTip.SetTip(cross, "Cerrar");
            cross.Click += (_, _) => close();
            row.Children.Add(cross);
        }

        var tab = new Border { Classes = { "sideTab" }, Child = row };
        tab.Classes.Set("on", on);
        return tab;
    }

    private void FillSideFiles(Gallery menu)
    {
        var recent = RecentPaths().Where(p => !IsSame(p, _path) && !_references.Exists(r => IsSame(p, r.Path)) && File.Exists(p)).Take(6).ToList();
        if (recent.Count > 0)
        {
            menu.Title("Consultar otro archivo");
            recent.ForEach(p => menu.Command(DocumentFile.IsPdf(p) ? "\ue415" : "\ue873", Path.GetFileName(p), () => ChooseSide(p)));
            menu.Rule();
        }

        menu.Command("\ue2c8", "Elegir un archivo...", () => ChooseSide(string.Empty));
    }

    private static bool IsSame(string path, string? other) => string.Equals(path, other, StringComparison.OrdinalIgnoreCase);

    // ---- Lo que se elige ----

    /// <summary>Abre ese archivo al lado, para consultarlo; sin ruta, se elige.</summary>
    internal async void ChooseSide(string path)
    {
        KeepPlace();
        if (_references.Find(r => IsSame(path, r.Path)) is { } open)
        {
            ChooseSide(open);
        }
        else if (path.Length > 0 ? await OpenReferenceAsync(path) : await PickReferenceAsync())
        {
            ShowSideKind(SideKind.Other);
        }
    }

    private async void ChooseSide(SideFile file, bool? asDocument = null)
    {
        var wanted = asDocument ?? file.AsDocument;
        if (wanted && !await ReadReferenceAsync(file))
        {
            return;
        }

        KeepPlace();
        (_reference, file.AsDocument) = (file, wanted);
        ShowSideKind(wanted ? SideKind.OtherAsDocument : SideKind.Other);
    }

    internal async void ChooseSide(SideKind kind)
    {
        if (kind == SideKind.TexPdf && TexEngine.Source == TexSource.None && !await OfferTexAsync())
        {
            return;
        }

        KeepPlace();
        if (IsLatex)
        {
            _texSide = kind;
        }
        else
        {
            _chosenSide = kind;
        }

        ShowSideKind(kind);
    }

    private void ShowSideKind(SideKind kind)
    {
        _sideKind = kind;
        _side.Document = null;
        FillSideTabs();
        if (Views.Mode == ViewMode.Split)
        {
            ArrangeViews();
            _ = Motion.EnterAsync(SideHost, Motion.Near, 0, Motion.Menu);
        }
        else
        {
            Views.Mode = ViewMode.Split;
        }
    }

    /// <summary>Recuerda por dónde va el archivo que se consulta, para volver ahí al elegir otra vez su pestaña.</summary>
    private void KeepPlace()
    {
        if (_shownKind is SideKind.Other or SideKind.OtherAsDocument && _reference is { } file && _side.Document is not null && OnScreen(_side))
        {
            file.Place = _side.TopBlock;
        }
    }

    /// <summary>Elige el archivo que se consulta al lado. No se puede cambiar desde ahí.</summary>
    private async Task<bool> PickReferenceAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Archivo para consultar", FileTypeFilter = DocumentFile.OpenTypes });
        if (files is not [var file, ..])
        {
            return false;
        }

        try
        {
            await using var stream = await file.OpenReadAsync();
            if (file.TryGetLocalPath() is { } path)
            {
                return await OpenReferenceAsync(path);
            }

            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            AddReference(ReadReference(buffer.ToArray(), file.Name, null));
            return true;
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo abrir {file.Name}: {FileErrors.ExplainOpening(exception)}";
            return false;
        }
    }

    private async Task<bool> OpenReferenceAsync(string path)
    {
        var name = Path.GetFileName(path);
        Status.Text = $"Abriendo {name}...";
        try
        {
            AddReference(DocumentFile.IsPdf(name) ? ReadReference(await File.ReadAllBytesAsync(path), name, path)
                : new SideFile { Name = name, Path = path, Document = await Task.Run(() => DocumentFile.Load(path)) });
            ShowStatus();
            return true;
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo abrir {name}: {FileErrors.ExplainOpening(exception)}";
            return false;
        }
    }

    /// <summary>Un PDF se consulta como es; lo demás, como documento.</summary>
    private static SideFile ReadReference(byte[] bytes, string name, string? path) => DocumentFile.IsPdf(name)
        ? new() { Name = name, Path = path, Pdf = ReadPdf(bytes, readOnly: true) }
        : new() { Name = name, Path = path, Document = DocumentFile.Load(new MemoryStream(bytes), name) };

    private void AddReference(SideFile file)
    {
        _references.Add(file);
        _reference = file;
    }

    /// <summary>Cierra su pestaña; si es la que se veía, pasa a la de al lado o a la de este documento.</summary>
    private void CloseReference(SideFile file)
    {
        var shown = file == _reference && _sideKind is SideKind.Other or SideKind.OtherAsDocument;
        var at = _references.IndexOf(file);
        _references.Remove(file);
        if (file == _reference)
        {
            _reference = _references.Count > 0 ? _references[Math.Min(at, _references.Count - 1)] : null;
        }

        if (!shown)
        {
            FillSideTabs();
        }
        else if (_reference is { } next)
        {
            ShowSideKind(next.AsDocument ? SideKind.OtherAsDocument : SideKind.Other);
        }
        else
        {
            ShowSideKind(_pdf is null ? OwnSide : SideKind.Other);
        }

        file.Pdf?.Dispose();
    }

    /// <summary>Lee como documento un PDF que se consulta, si aún no se hizo.</summary>
    private async Task<bool> ReadReferenceAsync(SideFile file)
    {
        if (file.Document is not null || file.Pdf is not { } pdf)
        {
            return true;
        }

        Status.Text = $"Leyendo el texto y las tablas de {file.Name}...";
        try
        {
            var bytes = pdf.Save();
            file.Document = await Task.Run(() => DocumentFile.Load(bytes, DocumentFile.Pdf, null));
            ShowStatus();
            return _references.Contains(file); // Se pudo cerrar mientras.
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo leer {file.Name}: {FileErrors.ExplainOpening(exception)}";
            return false;
        }
    }

    /// <summary>Abre en su propia ventana lo que se ve al lado.</summary>
    private void OpenSideApart()
    {
        if (_sideKind == SideKind.TexPdf)
        {
            OpenTexPdfApart();
        }
        else if (_reference?.Path is { } path)
        {
            OpenFile(path);
        }
    }

    // ---- Traer a mi documento ----

    private bool CanBring => _pdf is null && Pages.Document is not null && _shownKind is SideKind.Other or SideKind.OtherAsDocument
        && (ReferenceEquals(SideHost.Child, _side) ? _side.SelectedClipping() is not null : _reference?.Pdf?.HasSelection == true);

    /// <summary>Copia lo seleccionado al lado donde está el cursor del documento, sin tocar el portapapeles. De un PDF viene el texto.</summary>
    internal void Bring()
    {
        _bringBar.IsOpen = false;
        if (!CanBring || _reference is not { } file)
        {
            return;
        }

        FlushCode();
        var before = Pages.Document;
        if (ReferenceEquals(SideHost.Child, _side) && _side.SelectedClipping() is { } clipping)
        {
            Pages.Paste(clipping);
        }
        else if (file.Pdf is { } pdf)
        {
            Pages.TypeText(Paragraphs(pdf.SelectedText));
            Pages.RevealCaret();
        }

        if (ReferenceEquals(before, Pages.Document))
        {
            // En una diapositiva hay que estar escribiendo en un cuadro.
            Status.Text = "Haz clic en el cuadro de texto donde lo quieres y vuelve a pulsar «Traer a mi documento».";
            _bringBar.IsOpen = true;
            return;
        }

        _sideTimer.Stop();
        RefreshSide(); // Si se escribe en el código, que llegue ya.
        FocusText();
        SyncRibbon();
        Status.Text = $"Traído de {file.Name}. Ctrl+Z lo deshace.";
    }

    /// <summary>
    /// Un PDF parte el texto en renglones: une los que siguen la frase del anterior, que empiezan en minúscula o vienen tras uno
    /// largo sin punto.
    /// </summary>
    internal static string Paragraphs(string text)
    {
        const int longLine = 60;
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var result = new StringBuilder(lines[0]);
        for (var i = 1; i < lines.Length; i++)
        {
            var (last, next) = (lines[i - 1].TrimEnd(), lines[i].TrimStart());
            var split = last is [.., var letter, '-' or '\u00AD' or '\u0002'] && char.IsLetter(letter) && next is [var small, ..] && char.IsLower(small);
            var follows = split || (next is [var first, ..] && last is [.., var end] && (char.IsLower(first) || (last.Length >= longLine && end is not ('.' or ':' or ';' or '!' or '?'))));
            result.Length -= split ? 1 : 0;
            result.Append(split ? string.Empty : follows ? " " : "\n").Append(next);
        }

        return result.ToString();
    }
}
