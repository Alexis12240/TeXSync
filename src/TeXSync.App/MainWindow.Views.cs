using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using TeXSync.Tex;

namespace TeXSync.App;

/// <summary>
/// Las vistas del documento: donde se escribe, lo que se elige para el otro lado y el resultado. En LaTeX se escribe en el
/// código y las páginas, que también se pueden editar, van al otro lado; en los demás formatos, al revés. El documento es uno
/// solo, el de <c>Pages</c>: lo escrito en el código se vuelve a leer con él, y lo cambiado en las páginas se escribe en el código.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Lo que se puede ver en el otro lado.</summary>
    private enum SideKind
    {
        Code,

        /// <summary>Lo que sale al exportar: las mismas páginas, juntas con las que se escriben.</summary>
        Page,

        /// <summary>Otra parte del mismo documento: se desplaza por su cuenta.</summary>
        Apart,

        /// <summary>El PDF hecho por LaTeX, que se vuelve a hacer al dejar de escribir.</summary>
        TexPdf,

        /// <summary>El documento como el otro tipo: un artículo en diapositivas y una presentación en páginas.</summary>
        Converted,

        /// <summary>Otro archivo; un PDF, tal cual es.</summary>
        Other,

        /// <summary>El PDF que se consulta, leído como documento: lo que se copia de ahí conserva su formato.</summary>
        OtherAsDocument,
    }

    private readonly CodeEditor _code = new();

    internal CodeEditor CodePane => _code;

    /// <summary>Páginas que solo se miran: las de este documento, convertidas en diapositivas o las de otro archivo.</summary>
    private readonly DocumentView _side = new() { ReadOnly = true };

    private readonly DispatcherTimer _codeTimer = new();
    private readonly DispatcherTimer _sideTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _caretTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    private SideKind _sideKind = SideKind.Page;

    /// <summary>Lo que hay ahora en el otro lado: en la vista previa, siempre el resultado de este documento.</summary>
    private SideKind _shownKind = SideKind.Page;

    /// <summary>Lo elegido para el otro lado en los documentos que no son de LaTeX.</summary>
    private SideKind _chosenSide = SideKind.Page;

    /// <summary>El otro archivo que se consulta, y su nombre. De un PDF, sus páginas; el documento, solo si se pide.</summary>
    private (Document? Document, PdfView? Pdf, string Name, string? Path)? _reference;

    /// <summary>Dónde empieza cada bloque en el código que se ve; vacío si no se sabe.</summary>
    private ImmutableArray<int> _starts = [];

    /// <summary>Hay algo escrito en el código que las páginas aún no tienen.</summary>
    private bool _codePending;

    /// <summary>El cambio que llega a las páginas viene del código, así que no hay que volver a escribirlo en él.</summary>
    private bool _fromCode;

    /// <summary>Lo último donde se escribió fue el código.</summary>
    private bool _inCode;

    private bool _stacked;

    /// <summary>La parte de la pantalla, de 0 a 1, de donde se escribe.</summary>
    private double _share = 0.5;
    private bool _swapped;

    /// <summary>El zoom de las páginas antes de dividir la pantalla, para volver a él.</summary>
    private double? _zoomBefore;

    /// <summary>El documento abierto ya tiene su zoom de partida: una presentación se abre con la diapositiva entera.</summary>
    private bool _fitted;

    /// <summary>Las páginas se ajustan a su lado hasta que se les pone otro zoom: a lo ancho en la vista dividida y enteras si son diapositivas en la previa.</summary>
    private bool _fits;

    private bool _fitting;

    /// <summary>La diapositiva que se edita se ve entera: nadie eligió otro zoom.</summary>
    private bool _slideFits;

    /// <summary>El bloque que estaba arriba antes de cambiar de vista: los dos lados se abren por él.</summary>
    private int? _place;

    /// <summary>Se están colocando las vistas, así que lo que se desplacen no es de quien lee.</summary>
    private bool _placing;

    /// <summary>Hasta cuándo un desplazamiento es respuesta a otro, y no de quien lee.</summary>
    private long _following;

    private bool IsLatex => DocumentFile.FormatOf(_name, Pages.Document) == DocumentFile.Latex;

    /// <summary>Las páginas que mueve el zoom de la barra de estado.</summary>
    private DocumentView ShownPages => OnScreen(Pages) || !OnScreen(_side) ? Pages : _side;

    /// <summary>El zoom de lo que se ve: un PDF o las páginas del documento.</summary>
    private double ShownZoom
    {
        get => _pdf?.Zoom ?? ShownPages.Zoom;
        set
        {
            if (_pdf is { } pdf)
            {
                pdf.Zoom = value;
            }
            else
            {
                ShownPages.Zoom = value;
            }
        }
    }

    /// <summary>¿Se ve? Una vista que no está puesta en ningún lado no cuenta, aunque nadie la haya ocultado.</summary>
    private static bool OnScreen(Control view) => view.IsAttachedToVisualTree() && view.IsEffectivelyVisible;

    private void BuildViews()
    {
        _side.Background = null;
        Views.ModeChanged += (_, _) =>
        {
            var opening = _placing;
            ArrangeViews();
            if (!opening && !Views.IsDragging && Views.Mode != ViewMode.Edit)
            {
                _ = Motion.EnterAsync(SidePane, _stacked ? 0 : _swapped ? -80 : 80, _stacked ? 60 : 0, 320);
            }
        };
        Views.Sliding += share =>
        {
            _share = Math.Clamp(share ?? 0.5, 0.14, 0.86);
            Divide(Views.Mode);
        };
        DeskSplitter.DragCompleted += (_, _) => EndSplitterDrag();
        DeskSplitter.DoubleTapped += (_, _) =>
        {
            _share = 0.5;
            Divide(Views.Mode);
        };
        for (var i = 0; i < 3; i++)
        {
            var mode = (ViewMode)i;
            foreach (var key in new[] { Key.D1 + i, Key.NumPad1 + i })
            {
                KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(key, KeyModifiers.Control), Command = new Command(() => Views.Mode = _pdf is not null && mode == ViewMode.Preview ? Views.Mode : mode) });
            }
        }

        foreach (var key in new[] { Key.D0, Key.NumPad0 })
        {
            KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(key, KeyModifiers.Control), Command = new Command(() => ShownZoom = 1) });
        }

        EditViewButton.Click += (_, _) => Views.Mode = ViewMode.Edit;
        SplitViewButton.Click += (_, _) => Views.Mode = ViewMode.Split;
        PreviewViewButton.Click += (_, _) => Views.Mode = ViewMode.Preview;
        SwapSidesButton.Click += (_, _) => ToggleSide(ref _swapped);
        HeaderSwapButton.Click += (_, _) => ToggleSide(ref _swapped);
        StackSidesButton.Click += (_, _) => ToggleSide(ref _stacked);
        CloseSideButton.Click += (_, _) => Views.Mode = ViewMode.Edit;
        OpenSideButton.Click += (_, _) => OpenSideApart();
        SideBox.SelectionChanged += (_, _) =>
        {
            if (!_syncing && SideBox.SelectedItem is ComboBoxItem { Tag: { } choice })
            {
                ChooseSide(choice as SideKind? ?? SideKind.Other, choice as string);
            }
        };

        LinkSidesButton.IsCheckedChanged += (_, _) => Settings.LinkSides = LinkSidesButton.IsChecked == true;
        _code.Written += (_, _) =>
        {
            _codePending = true;
            _codeTimer.Stop();
            if (AutoCompileButton.IsChecked == true)
            {
                _codeTimer.Start();
            }
        };
        _codeTimer.Interval = TimeSpan.FromMilliseconds(300);
        _codeTimer.Tick += (_, _) => ReadCode();
        _code.AddHandler(GotFocusEvent, (_, _) => EnterCode(true), handledEventsToo: true); // El editor da el aviso por atendido.
        Pages.GotFocus += (_, _) => EnterCode(false);
        _code.CaretMoved += (_, _) =>
        {
            _caretTimer.Stop();
            _caretTimer.Start();
        };
        _caretTimer.Tick += (_, _) =>
        {
            _caretTimer.Stop();
            if (_inCode && !_codePending)
            {
                CaretFromCode();
            }
        };

        // Una orden de la cinta se aplica donde está el cursor del código, así que antes las páginas se ponen al día.
        Ribbon.AddHandler(PointerPressedEvent, (_, _) => FlushCode(), RoutingStrategies.Tunnel);
        Ribbon.AddHandler(KeyDownEvent, (_, _) => FlushCode(), RoutingStrategies.Tunnel);

        BuildProblems();
        _sideTimer.Tick += (_, _) =>
        {
            _sideTimer.Stop();
            RefreshSide();
        };
        Pages.DocumentChanged += (_, _) =>
        {
            if (!_fromCode)
            {
                _sideTimer.Stop();
                _sideTimer.Start();
            }
            else if (!IsLatex || _sideKind != SideKind.Page)
            {
                _sideTimer.Start();
            }
        };
        Pages.SelectionChanged += (_, _) =>
        {
            if (!_inCode && LinkSidesButton.IsChecked == true && OnScreen(_code) && Pages.CaretBlock is { } block && OffsetOf(block) is { } offset)
            {
                Follow(() => _code.Reveal(offset));
            }
        };

        _code.Scrolled += (_, _) => FollowScroll(_code);
        Pages.Scrolled += (_, _) => FollowScroll(Pages);
        _side.Scrolled += (_, _) => FollowScroll(_side);
        _side.ZoomChanged += (_, _) => ShowZoom();
        foreach (var view in new[] { Pages, _side })
        {
            view.ZoomChanged += (_, _) => _fits &= _fitting;
        }

        Pages.ZoomChanged += (_, _) => _slideFits &= _fitting || Views.Mode != ViewMode.Edit;

        foreach (var host in new[] { MainHost, SideHost })
        {
            host.SizeChanged += (_, _) => FitSides();
        }

        ArrangeViews();
    }

    private void EnterCode(bool code)
    {
        if (_inCode != code)
        {
            _inCode = code;
            SyncRibbonTabs();
            SyncRibbon();
        }
    }

    /// <summary>Lleva el teclado a donde se estaba escribiendo: el código o las páginas.</summary>
    private void FocusText()
    {
        if (_pdf is { } pdf)
        {
            pdf.Focus();
        }
        else if (OnScreen(_code) && (_inCode || !OnScreen(Pages)))
        {
            _code.FocusText();
        }
        else
        {
            Pages.Focus();
        }
    }

    /// <summary>Prepara las vistas para un documento recién abierto: dividida o no, según la configuración.</summary>
    private void OpenViews()
    {
        _codeTimer.Stop();
        _codePending = false;
        _inCode = IsLatex; // Un .tex se escribe en el código.
        _starts = [];
        _zoomBefore = null;
        _fitted = _slideFits = false;
        CloseTexPdf();
        _sideKind = IsLatex ? SideKind.Page : _chosenSide;
        FillSideBox();
        ShowCode(fresh: true);
        _side.Document = null;
        (_place, _placing) = (null, true); // Por el principio, no por donde iba el documento anterior.
        var mode = (IsLatex ? Settings.SplitCode : Settings.SplitPages) ? ViewMode.Split : ViewMode.Edit;
        if (Views.Mode == mode)
        {
            ArrangeViews();
        }
        else
        {
            Views.Mode = mode;
        }
    }

    private void FillSideBox()
    {
        var converted = (SideKind.Converted, Pages.HasSlides ? "Como páginas" : "Como diapositivas");
        List<(SideKind Kind, string Name)> choices = _pdf is not null ? []
            : IsLatex ? [(SideKind.Page, "Páginas"), (SideKind.TexPdf, "Cómo queda en PDF"), converted]
            : [(SideKind.Page, "Cómo queda en PDF"), (SideKind.Code, "Código LaTeX"), (SideKind.Apart, "Otra parte de este archivo"), converted];
        var was = _syncing;
        _syncing = true;
        var items = choices.Select(c => new ComboBoxItem { Content = c.Name, Tag = c.Kind }).ToList();
        items.Add(new ComboBoxItem { Content = "Consultar otro archivo", IsEnabled = false, FontSize = 12 });
        if (_reference is { } other)
        {
            items.Add(new ComboBoxItem { Content = other.Name, Tag = SideKind.Other });
            if (other.Pdf is not null)
            {
                items.Add(new ComboBoxItem { Content = $"{other.Name}, para copiar con formato", Tag = SideKind.OtherAsDocument });
            }
        }

        var recent = RecentPaths().Where(p => !string.Equals(p, _path, StringComparison.OrdinalIgnoreCase) && !string.Equals(p, _reference?.Path, StringComparison.OrdinalIgnoreCase) && File.Exists(p));
        items.AddRange(recent.Take(5).Select(p => new ComboBoxItem { Content = Path.GetFileName(p), Tag = p }));
        items.Add(new ComboBoxItem { Content = "Elegir un archivo...", Tag = string.Empty });
        SideBox.ItemsSource = items;
        SideBox.SelectedItem = items.Find(i => i.Tag is SideKind kind && kind == _sideKind) ?? (_pdf is null ? items[0] : null);
        LinkSidesButton.IsVisible = _pdf is null && _sideKind is SideKind.Code or SideKind.Page or SideKind.Converted;
        OpenSideButton.IsVisible = _sideKind == SideKind.TexPdf || (_sideKind is SideKind.Other or SideKind.OtherAsDocument && _reference?.Path is not null);
        _syncing = was;
    }

    /// <summary>Abre ese archivo al lado, para consultarlo.</summary>
    internal void ChooseSide(string path) => ChooseSide(SideKind.Other, path);

    /// <param name="path">El archivo que se consulta, si no es el que ya estaba; vacío para elegirlo.</param>
    private async void ChooseSide(SideKind kind, string? path = null)
    {
        var ready = path is { Length: > 0 } ? await OpenReferenceAsync(path)
            : path is not null ? await PickReferenceAsync()
            : kind == SideKind.OtherAsDocument ? await ReadReferenceAsync()
            : kind != SideKind.TexPdf || TexEngine.Source != TexSource.None || await OfferTexAsync();
        if (!ready)
        {
            FillSideBox();
            return;
        }

        _sideKind = kind;
        if (!IsLatex && _pdf is null)
        {
            _chosenSide = kind is SideKind.Other or SideKind.OtherAsDocument ? _chosenSide : kind;
        }

        _side.Document = null;
        FillSideBox();
        if (Views.Mode == ViewMode.Split)
        {
            ArrangeViews();
        }
        else
        {
            Views.Mode = ViewMode.Split;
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
            SetReference(buffer.ToArray(), file.Name, null);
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
            if (DocumentFile.IsPdf(name))
            {
                SetReference(await File.ReadAllBytesAsync(path), name, path);
            }
            else
            {
                var document = await Task.Run(() => DocumentFile.Load(path));
                CloseReference();
                _reference = (document, null, name, path);
            }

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
    private void SetReference(byte[] bytes, string name, string? path)
    {
        (Document? Document, PdfView? Pdf) read = DocumentFile.IsPdf(name) ? (null, ReadPdf(bytes, readOnly: true))
            : (DocumentFile.Load(new MemoryStream(bytes), name), null);
        CloseReference();
        _reference = (read.Document, read.Pdf, name, path);
    }

    private void CloseReference()
    {
        if (_reference?.Pdf is { } pdf)
        {
            SideHost.Child = ReferenceEquals(SideHost.Child, pdf) ? null : SideHost.Child;
            pdf.Dispose();
        }

        _reference = null;
    }

    /// <summary>Lee como documento el PDF que se consulta, si aún no se hizo.</summary>
    private async Task<bool> ReadReferenceAsync()
    {
        if (_reference is not { } reference)
        {
            return false;
        }

        if (reference.Document is not null || reference.Pdf is not { } pdf)
        {
            return true;
        }

        Status.Text = $"Leyendo el texto y las tablas de {reference.Name}...";
        try
        {
            var bytes = pdf.Save();
            var document = await Task.Run(() => DocumentFile.Load(bytes, DocumentFile.Pdf, null));
            ShowStatus();
            if (_reference is not { } still || !ReferenceEquals(still.Pdf, pdf))
            {
                return false; // Se eligió otro mientras.
            }

            _reference = still with { Document = document };
            return true;
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Status.Text = $"No se pudo leer {reference.Name}: {FileErrors.ExplainOpening(exception)}";
            return false;
        }
    }

    /// <summary>Abre en su propia ventana lo que se ve al lado.</summary>
    private void OpenSideApart()
    {
        if (_sideKind == SideKind.TexPdf && _texPdf is { } made)
        {
            OpenWindow().ShowPdf(ReadPdf(made.Save()), null, Path.GetFileNameWithoutExtension(_name) + ".pdf");
        }
        else if (_reference?.Path is { } path)
        {
            OpenFile(path);
        }
    }

    private void ToggleSide(ref bool option)
    {
        option = !option;
        if (Views.Mode == ViewMode.Split)
        {
            ArrangeViews();
        }
        else
        {
            Views.Mode = ViewMode.Split;
        }
    }

    /// <summary>Coloca lo que se ve en cada lado según el selector y lo pone al día.</summary>
    private void ArrangeViews()
    {
        var mode = Views.Mode;
        if (_pdf is not null && mode == ViewMode.Preview)
        {
            Views.Mode = ViewMode.Edit; // Un PDF ya es el resultado.
            return;
        }

        FlushCode();
        if (!_placing)
        {
            _place = TopBlock();
        }

        _placing = true;
        EditViewButton.IsChecked = mode == ViewMode.Edit;
        SplitViewButton.IsChecked = mode == ViewMode.Split;
        PreviewViewButton.IsChecked = mode == ViewMode.Preview;
        StackSidesButton.IsChecked = _stacked;

        // En la vista previa se ven las páginas de este documento como quedan, aunque al lado se consulte otra cosa.
        var side = mode == ViewMode.Preview ? SideKind.Page : _sideKind;
        if (side != _shownKind)
        {
            _shownKind = side;
            _side.Document = null;
        }

        _side.AsPrinted = side == SideKind.Page;
        Control main = _pdf is not null ? _pdfPane : IsLatex ? _code : Pages;
        var other = SideOf(side);
        _code.ReadOnly = !IsLatex;
        MainHost.Child = null;
        SideHost.Child = null;
        WritePane.IsVisible = mode != ViewMode.Preview;
        SidePane.IsVisible = mode != ViewMode.Edit;
        SideHeader.IsVisible = DeskSplitter.IsVisible = mode == ViewMode.Split;
        if (mode != ViewMode.Preview)
        {
            MainHost.Child = main;
        }

        if (mode != ViewMode.Edit)
        {
            SideHost.Child = other;
        }

        Divide(mode);
        SyncNotes();
        FitPages(mode);
        RefreshSide();
        Dispatcher.UIThread.Post(PlaceViews, DispatcherPriority.Loaded);
        ShowZoom();
        SyncSlideStrip();
        SyncRibbonTabs();
        if (Main.IsVisible)
        {
            Dispatcher.UIThread.Post(FocusText, DispatcherPriority.Loaded);
        }
    }

    /// <summary>La vista que enseña eso al otro lado.</summary>
    private Control SideOf(SideKind kind) => kind switch
    {
        SideKind.Code => _code,
        SideKind.Page when IsLatex => Pages,
        SideKind.TexPdf => _texPdf ?? (Control)Hint("LaTeX está haciendo el PDF…"),
        SideKind.Other when _reference?.Pdf is { } pdf => pdf,
        SideKind.Other or SideKind.OtherAsDocument when _reference is not null => _side,
        _ when _pdf is not null => Hint("Elige arriba qué archivo quieres ver a este lado."),
        _ => _side,
    };

    private static TextBlock Hint(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };

    /// <summary>Reparte el sitio: a los lados o uno sobre otro, y en qué orden.</summary>
    private void Divide(ViewMode mode)
    {
        var first = _swapped ? 1 - _share : _share;
        var parts = mode == ViewMode.Split ? FormattableString.Invariant($"{first:0.####}*,Auto,{1 - first:0.####}*") : "*";
        Desk.ColumnDefinitions = _stacked && mode == ViewMode.Split ? [] : new ColumnDefinitions(parts);
        Desk.RowDefinitions = _stacked && mode == ViewMode.Split ? new RowDefinitions(parts) : [];
        DeskSplitter.ResizeDirection = _stacked ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        DeskSplitter.Width = _stacked ? double.NaN : 18;
        DeskSplitter.Height = _stacked ? 18 : double.NaN;
        SplitGrip.Width = _stacked ? 64 : 16;
        SplitGrip.Height = _stacked ? 16 : 64;
        SplitGripIcon.Text = _stacked ? "\ue5d3" : "\ue5d4";
        void Put(Control control, int place)
        {
            Grid.SetColumn(control, _stacked ? 0 : place);
            Grid.SetRow(control, _stacked ? place : 0);
        }

        var split = mode == ViewMode.Split;
        Put(WritePane, split && _swapped ? 2 : 0);
        Put(DeskSplitter, split ? 1 : 0);
        Put(SidePane, split && !_swapped ? 2 : 0);
    }

    /// <summary>La división se queda donde se suelta; llevada hasta un borde, cierra ese lado.</summary>
    private void EndSplitterDrag()
    {
        var (whole, main) = _stacked ? (Desk.Bounds.Height, WritePane.Bounds.Height) : (Desk.Bounds.Width, WritePane.Bounds.Width);
        var share = main / Math.Max(1, whole - DeskSplitter.Bounds.Width);
        var own = _pdf is null && _sideKind is not (SideKind.Other or SideKind.OtherAsDocument); // La vista previa no es del archivo que se consulta.
        var mode = share > 0.93 ? ViewMode.Edit : share < 0.07 && own ? ViewMode.Preview : ViewMode.Split;
        _share = mode != ViewMode.Split || Math.Abs(share - 0.5) < 0.015 ? 0.5 : Math.Max(share, 0.07);
        if (mode == ViewMode.Split)
        {
            Divide(mode);
        }
        else
        {
            Views.Mode = mode;
        }
    }

    /// <summary>Al dividir, la hoja se hace más pequeña en vez de quedar cortada; al volver, recupera su zoom.</summary>
    private void FitPages(ViewMode mode)
    {
        var fresh = !_fitted;
        _fitted = true;
        if (mode != ViewMode.Split)
        {
            _slideFits |= fresh && Pages.HasSlides;
            if (_slideFits && Pages.HasSlides && mode == ViewMode.Edit)
            {
                _zoomBefore = null;
                Dispatcher.UIThread.Post(FitSlide, DispatcherPriority.Loaded);
            }
            else if (_zoomBefore is { } before)
            {
                Pages.Zoom = before;
                _zoomBefore = null;
            }

            _side.Zoom = Pages.Zoom;
            _fits = mode == ViewMode.Preview;
            return;
        }

        _zoomBefore ??= Pages.Zoom;
        _fits = true;
    }

    /// <summary>La diapositiva entera en su sitio. Sigue así al abrir un panel o cambiar la ventana, hasta que se elija otro zoom.</summary>
    private void FitSlide()
    {
        if (!Pages.HasSlides || Views.Mode != ViewMode.Edit)
        {
            return;
        }

        _fitting = _slideFits = true;
        Pages.ZoomToPage();
        _fitting = false;
    }

    /// <summary>Ajusta las páginas a su lado, que cambia con la ventana, los paneles y el divisor.</summary>
    private void FitSides()
    {
        if (Views.Mode == ViewMode.Edit && _slideFits)
        {
            FitSlide();
            return;
        }

        if (Views.Mode == ViewMode.Edit || !_fits)
        {
            return;
        }

        _fitting = true;
        _following = Environment.TickCount64 + 250;
        if (Views.Mode == ViewMode.Preview)
        {
            if (OnScreen(_side) && _side.HasSlides && _side.TopBlock is { } slide)
            {
                _side.ZoomToPage();
                _side.ShowBlock(slide);
            }

            _fitting = false;
            return;
        }

        foreach (var view in new[] { Pages, _side }.Where(v => OnScreen(v)))
        {
            var top = view.TopBlock;
            view.ZoomToWidth();
            view.Zoom = Math.Min(view.Zoom, 1);
            if (!_placing && top is { } block && view.TopBlock != block)
            {
                view.ShowBlock(block);
            }
        }

        _fitting = false;
    }

    /// <summary>El bloque por el que va lo que se lee; <c>null</c> si no se sabe.</summary>
    private int? TopBlock() => IsLatex && OnScreen(_code) ? BlockAt(_code.TopOffset) ?? 0 // El preámbulo va antes del primero.
        : OnScreen(Pages) ? Pages.ReadingBlock
        : OnScreen(_side) && _shownKind is SideKind.Page or SideKind.Apart ? _side.TopBlock
        : _place;

    /// <summary>Con las vistas ya en su sitio, ajusta su zoom y las lleva todas al bloque que se estaba leyendo.</summary>
    private void PlaceViews()
    {
        FitSides();
        foreach (var view in new[] { Pages, _side })
        {
            ShowPlace(view);
        }

        ShowCodePlace();
        if (_shownKind == SideKind.Converted && _side.Document is not null)
        {
            FollowProgress(IsLatex ? _code : Pages);
        }

        _placing = false;
    }

    /// <summary>Lleva unas páginas al sitio que se lee. Las diapositivas de un artículo y otro archivo tienen otros bloques.</summary>
    private void ShowPlace(DocumentView view)
    {
        if (_place is { } place && OnScreen(view) && (place == 0 || view.TopBlock != place) && (view == Pages || _shownKind is SideKind.Page or SideKind.Apart))
        {
            Follow(() => view.ShowBlock(place));
        }
    }

    private void ShowCodePlace()
    {
        if (_place is { } place && OnScreen(_code) && BlockAt(_code.TopOffset) != place && OffsetOf(place) is { } offset)
        {
            Follow(() => _code.ShowAtTop(place == 0 ? 0 : offset));
        }
    }

    /// <summary>Pone un documento en el otro lado; si estaba vacío, con su zoom y por donde se va leyendo.</summary>
    private void ShowSide(Document document)
    {
        var first = _side.Document is null;
        _following = Environment.TickCount64 + 250;
        _side.Update(document);
        if (first)
        {
            _side.UpdateLayout();
            FitSides();
            if (_shownKind == SideKind.Converted)
            {
                FollowProgress(IsLatex ? _code : Pages);
            }
            else
            {
                ShowPlace(_side);
            }
        }
    }

    /// <summary>Pone al día lo que se ve al otro lado, y el código aunque no se vea si es donde se escribe.</summary>
    private async void RefreshSide()
    {
        if (_shownKind is SideKind.Other or SideKind.OtherAsDocument && OnScreen(_side) && _reference?.Document is { } reference)
        {
            ShowSide(reference);
        }

        if (Pages.Document is not { } document)
        {
            return;
        }

        if (IsLatex)
        {
            ShowCode();
            if (_shownKind == SideKind.TexPdf)
            {
                TexPdfSoon();
            }
        }
        else if (OnScreen(_code))
        {
            // Escribir en LaTeX un documento largo tarda: se hace aparte y solo cuenta lo último.
            var path = _file?.DocumentPath;
            var (text, starts) = await Task.Run(() =>
            {
                var code = LatexCode.Of(document, path, DocumentFile.Painter);
                return (code, StartsOf(code, document));
            });
            if (ReferenceEquals(document, Pages.Document) && !IsLatex)
            {
                var first = _code.Text.Length == 0;
                _code.Show(text, fresh: first);
                _starts = starts;
                if (first)
                {
                    Dispatcher.UIThread.Post(ShowCodePlace, DispatcherPriority.Loaded);
                }
            }
        }

        if (!OnScreen(_side))
        {
            return;
        }

        switch (_shownKind)
        {
            case SideKind.Page or SideKind.Apart:
                ShowSide(document);
                break;
            case SideKind.Converted:
                var slides = await Task.Run(() => DocumentFile.Converted(document));
                if (ReferenceEquals(document, Pages.Document) && _shownKind == SideKind.Converted)
                {
                    ShowSide(slides);
                }

                break;
        }
    }

    // ---- El código de un documento de LaTeX ----

    /// <summary>Escribe en el código lo que ha cambiado en las páginas.</summary>
    private void ShowCode(bool fresh = false)
    {
        if (!IsLatex || _codePending || Pages.Document is not { } document)
        {
            if (fresh)
            {
                _code.Show(string.Empty, fresh: true);
            }

            return;
        }

        (var text, _newFigures) = LatexCode.With(document, _file?.DocumentPath, DocumentFile.Painter);
        var changed = _code.Show(text, fresh);
        if (changed is null && !_starts.IsEmpty)
        {
            return;
        }

        _starts = LatexCode.BlockStarts(document) is { IsEmpty: false } own && fresh ? own : StartsOf(text, document);
        if (changed is { } end && _inCode && !fresh)
        {
            _code.Select(end, 0);
        }
    }

    /// <summary>Dónde empieza en el código cada bloque del documento; se vuelve a leer, porque el código puede ser nuevo.</summary>
    private static ImmutableArray<int> StartsOf(string code, Document document)
    {
        var starts = LatexCode.BlockStarts(LatexFile.Load(System.Text.Encoding.UTF8.GetBytes(code)));
        return starts.Length == document.Blocks.Length || starts.IsEmpty ? starts
            : [.. document.Blocks.Select((_, i) => starts[(int)((long)i * starts.Length / document.Blocks.Length)])];
    }

    /// <summary>Vuelve a leer el código escrito y enseña sus páginas.</summary>
    private void ReadCode()
    {
        _codeTimer.Stop();
        if (!_codePending || Pages.Document is not { } document || !IsLatex)
        {
            return;
        }

        var watch = Stopwatch.StartNew();
        _codePending = false;
        if (LatexCode.Apply(document, _code.Text, _file?.DocumentPath, DocumentFile.Painter) is not { } read)
        {
            Status.Text = "Primero guarda (Ctrl+S): hay cambios en los archivos que este trae con \\input.";
            ShowCode();
            return;
        }

        _starts = LatexCode.BlockStarts(read);
        _fromCode = true;
        try
        {
            Pages.Update(read);
        }
        finally
        {
            _fromCode = false;
        }

        CaretFromCode();

        // Cuanto más tarda en leerse, más se espera a que se deje de escribir.
        _codeTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(watch.ElapsedMilliseconds * 3, 300, 2000));
    }

    /// <summary>Deja el documento al día con el código y su cursor, antes de guardarlo o de aplicarle una orden.</summary>
    internal void FlushCode()
    {
        if (_codePending)
        {
            ReadCode();
        }
        else if (_inCode && _caretTimer.IsEnabled)
        {
            _caretTimer.Stop();
            CaretFromCode();
        }
    }

    /// <summary>Pone el cursor de las páginas donde está el del código, para que la cinta actúe ahí.</summary>
    private void CaretFromCode()
    {
        if (!_inCode || BlockAt(_code.Caret) is not { } block || _code.Caret > _code.Text.Length)
        {
            return;
        }

        var start = Math.Max(_starts[block], _code.Caret - 60);
        var line = _code.Text[start.._code.Caret];
        Pages.PlaceCaret(block, line[(line.LastIndexOfAny(['{', '}', '\n', '$', '\\', '%']) + 1)..]);
        if (LinkSidesButton.IsChecked == true && OnScreen(Pages))
        {
            Follow(Pages.RevealCaret);
        }
    }

    private int? BlockAt(int offset)
    {
        var best = -1;
        for (var i = 0; i < _starts.Length; i++)
        {
            if (_starts[i] >= 0 && _starts[i] <= offset && (best < 0 || _starts[i] >= _starts[best]))
            {
                best = i;
            }
        }

        return best < 0 ? null : best;
    }

    private int? OffsetOf(int block)
    {
        while (block >= 0 && block < _starts.Length && _starts[block] < 0)
        {
            block--;
        }

        return block >= 0 && block < _starts.Length ? _starts[block] : null;
    }

    // ---- Los dos lados juntos ----

    private void Follow(Action scroll)
    {
        _following = Environment.TickCount64 + 250;
        scroll();
    }

    /// <summary>Al desplazar un lado, el otro va al mismo sitio del documento.</summary>
    private void FollowScroll(Control moved)
    {
        if (Views.Mode != ViewMode.Split || LinkSidesButton.IsChecked != true || _placing || Environment.TickCount64 < _following || _codePending || _shownKind is not (SideKind.Code or SideKind.Page or SideKind.Converted))
        {
            return;
        }

        if (_shownKind == SideKind.Converted)
        {
            // Los bloques son otros: van a la misma altura del documento.
            FollowProgress(moved);
            return;
        }

        var block = moved == _code ? BlockAt(_code.TopOffset) : ((DocumentView)moved).TopBlock;
        if (block is not { } top)
        {
            return;
        }

        foreach (var view in new[] { Pages, _side }.Where(v => v != moved && OnScreen(v)))
        {
            Follow(() => view.ShowBlock(top));
        }

        if (moved != _code && OnScreen(_code) && OffsetOf(top) is { } offset)
        {
            Follow(() => _code.ShowAtTop(offset));
        }
    }

    private void FollowProgress(Control moved)
    {
        var progress = moved == _code ? _code.Progress : ((DocumentView)moved).Progress;
        if (moved != _side && OnScreen(_side))
        {
            Follow(() => _side.Progress = progress);
        }
        else if (moved == _side && OnScreen(Pages))
        {
            Follow(() => Pages.Progress = progress);
        }
        else if (moved == _side && OnScreen(_code))
        {
            Follow(() => _code.Progress = progress);
        }
    }

    private void ShowZoom()
    {
        var zoom = ShownZoom;
        var was = _syncing;
        _syncing = true;
        ZoomSlider.Value = zoom * 100;
        _syncing = was;
        ZoomLabel.Content = $"{Math.Round(zoom * 100)} %";
        ZoomControls.IsVisible = _pdf is not null || OnScreen(Pages) || OnScreen(_side);
    }
}
