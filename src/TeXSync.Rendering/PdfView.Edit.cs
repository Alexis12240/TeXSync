using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>Lo que se hace en un PDF: marcarlo, llenarlo, corregirlo y mover sus páginas.</summary>
public sealed partial class PdfView
{
    private static readonly Cursor Arrow = new(StandardCursorType.Arrow);
    private static readonly Cursor Beam = new(StandardCursorType.Ibeam);
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private static readonly Cursor Cross = new(StandardCursorType.Cross);

    /// <summary>La nota, el resaltado o el dibujo elegido.</summary>
    private string? _chosen;

    /// <summary>La página donde se arrastra, y por dónde ha pasado el ratón.</summary>
    private int _dragPage;
    private List<(double X, double Y)>? _drag;

    /// <summary>La imagen que se va a poner.</summary>
    private (byte[] Pixels, int Width, int Height)? _picture;

    /// <summary>Lo que hace el cuadro abierto al aceptarlo.</summary>
    private Action? _accept;

    /// <summary>Lo que se va a comentar cuando se escriba la nota: unos renglones o un sitio.</summary>
    private (int Page, ImmutableArray<PdfBox> Rows, double X, double Y)? _noted;

    public PdfTool Tool { get; private set; }

    /// <summary>El color de los resaltados nuevos, en <c>RRGGBB</c>.</summary>
    public string HighlightColor { get; set; } = "FFE14D";

    /// <summary>El color de los dibujos nuevos, en <c>RRGGBB</c>.</summary>
    public string InkColor { get; set; } = "1D4ED8";

    /// <summary>El grosor de los dibujos nuevos, en puntos.</summary>
    public double InkWidth { get; set; } = 1.6;

    public event Action? ToolChanged;

    /// <summary>Se tocó una nota: hay que enseñarla.</summary>
    public event Action<string>? NoteChosen;

    /// <summary>Ya se sabe dónde va una nota nueva: falta escribirla, y ponerla con <see cref="AddNote"/>.</summary>
    public event Action<string>? NoteAsked;

    /// <summary>Elige una herramienta; con texto seleccionado, Resaltar y Nota se aplican a él al momento.</summary>
    public void SetTool(PdfTool tool)
    {
        CloseOverlay(save: true);
        ChangeTool(tool);
    }

    private void ChangeTool(PdfTool tool)
    {
        if (tool == PdfTool.Highlight && HasSelection)
        {
            HighlightSelection();
            tool = PdfTool.None;
        }
        else if (tool == PdfTool.Note && HasSelection)
        {
            AskNote();
            tool = PdfTool.None;
        }

        _picture = tool == PdfTool.Picture ? _picture : null;
        _drag = null;
        Tool = tool;
        _sheets.Cursor = tool switch
        {
            PdfTool.None or PdfTool.Highlight or PdfTool.Correct => Beam,
            PdfTool.Note or PdfTool.Check => Hand,
            _ => Cross,
        };
        _sheets.Redraw();
        ToolChanged?.Invoke();
    }

    /// <summary>Prepara una imagen: el siguiente clic o arrastre dice dónde va. Falso si no se puede leer.</summary>
    public bool TakePicture(byte[] content)
    {
        try
        {
            using var picture = Pictures.Decode(content);
            if (picture is null)
            {
                return false;
            }

            using var copy = new RenderTargetBitmap(picture.PixelSize);
            using (var context = copy.CreateDrawingContext())
            {
                context.DrawImage(picture, new Rect(picture.Size), new Rect(0, 0, picture.PixelSize.Width, picture.PixelSize.Height));
            }

            var (width, height) = (picture.PixelSize.Width, picture.PixelSize.Height);
            var pixels = new byte[width * height * 4];
            unsafe
            {
                fixed (byte* first = pixels)
                {
                    copy.CopyPixels(new PixelRect(0, 0, width, height), (nint)first, pixels.Length, width * 4);
                }
            }

            // PDFium quiere el color sin mezclar con la transparencia, y en el orden azul, verde, rojo.
            var swap = copy.Format == PixelFormats.Rgba8888;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (swap)
                {
                    (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                }

                if (pixels[i + 3] is > 0 and < 255 and var alpha)
                {
                    for (var c = i; c < i + 3; c++)
                    {
                        pixels[c] = (byte)Math.Min(255, pixels[c] * 255 / alpha);
                    }
                }
            }

            _picture = (pixels, width, height);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException or NullReferenceException)
        {
            return false;
        }

        SetTool(PdfTool.Picture);
        return true;
    }

    // ---- Notas ----

    /// <summary>Las notas, en el orden de las páginas.</summary>
    public ImmutableArray<PdfNote> Notes()
    {
        var notes = ImmutableArray.CreateBuilder<PdfNote>();
        for (var page = 0; page < PageCount; page++)
        {
            foreach (var mark in (_marks.TryGetValue(page, out var known) ? known : _marks[page] = _file.Marks(page)).Where(m => m.Kind == PdfMarkKind.Note || m.Text.Length > 0))
            {
                notes.Add(new PdfNote(mark.Id, page + 1, mark.Kind == PdfMarkKind.Highlight ? TextIn(page, mark.Box) : string.Empty, mark.Text, mark.Author, mark.Changed, mark.IsDone));
            }
        }

        return notes.ToImmutable();
    }

    private string TextIn(int page, PdfBox box) =>
        string.Concat(LettersOf(page).Where(l => l.Text == "\n" || (l.Box.Width > 0 && box.Contains((l.Box.Left + l.Box.Right) / 2, (l.Box.Top + l.Box.Bottom) / 2))).Select(l => l.Text == "\n" ? " " : l.Text)).Trim();

    /// <summary>Pide el texto de una nota sobre lo seleccionado; sin selección, primero dónde va.</summary>
    public void AskNote()
    {
        if (Selection() is not { } selection)
        {
            SetTool(PdfTool.Note);
            Said?.Invoke("Haz clic donde va la nota.");
            return;
        }

        var part = SelectedParts().First();
        _noted = (selection.First.Page, [.. ReadingOf(part.Page).Boxes(part.First, part.End)], 0, 0);
        NoteAsked?.Invoke(SelectedText);
    }

    /// <summary>Escribe la nota que se pidió; devuelve cuál es.</summary>
    public string? AddNote(string text)
    {
        if (_noted is not { } noted)
        {
            return null;
        }

        _noted = null;
        var id = noted.Rows.IsEmpty ? _file.AddNote(noted.Page, noted.X, noted.Y, text, Author) : _file.Highlight(noted.Page, noted.Rows, HighlightColor, Author, text);
        Choose(id);
        return id;
    }

    public void ChangeNote(string id, string text) => OnNote(id, page => _file.ChangeNote(page, id, text));

    /// <summary>Responde a una nota. PDFium no sabe enlazar una nota con otra: la respuesta va debajo, en el mismo texto, que todos los programas enseñan.</summary>
    public void ReplyToNote(string id, string text) =>
        OnNote(id, page => _file.ChangeNote(page, id, $"{_file.Marks(page).First(m => m.Id == id).Text}\n\n{Author}: {text}"));

    public void ResolveNote(string id, bool done) => OnNote(id, page => _file.ResolveNote(page, id, done));

    public void RemoveNote(string id) => OnNote(id, page => _file.RemoveMark(page, id));

    /// <summary>Lleva a una nota y la señala.</summary>
    public void GoToNote(string id) => OnNote(id, page =>
    {
        Choose(id);
        Reveal(page, MarksOf(page).FirstOrDefault(m => m.Id == id)?.Box ?? default);
    });

    private void OnNote(string id, Action<int> action)
    {
        for (var page = 0; page < PageCount; page++)
        {
            if (_file.Marks(page).Any(m => m.Id == id))
            {
                action(page);
                return;
            }
        }
    }

    private void Choose(string? id)
    {
        _chosen = id;
        _sheets.Redraw();
    }

    private void HighlightSelection()
    {
        // Las partes se leen antes: al resaltar una página se suelta la selección.
        foreach (var (page, rows) in SelectedParts().Select(p => (p.Page, ReadingOf(p.Page).Boxes(p.First, p.End))).ToList())
        {
            _file.Highlight(page, rows, HighlightColor, Author);
        }
    }

    // ---- Ratón ----

    private void OnPress(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual source && _sheets.Overlay is { } open && (source == open.Control || open.Control.IsVisualAncestorOf(source)))
        {
            return;
        }

        var buttons = e.GetCurrentPoint(_sheets).Properties;
        if (!buttons.IsLeftButtonPressed && !buttons.IsRightButtonPressed)
        {
            return;
        }

        CloseOverlay(save: true);
        Focus();
        var (page, x, y) = PageAt(e.GetPosition(_sheets));
        if (buttons.IsRightButtonPressed)
        {
            // El menú contextual (ContextFlyout, de la app) se abre al soltar, sobre lo que quede elegido.
            PressSecondary(page, x, y);
            return;
        }

        var (width, height) = _sizes[page];
        var inside = x >= 0 && y >= 0 && x <= width && y <= height;
        e.Handled = true;
        switch (Tool)
        {
            case PdfTool.Note when inside:
                _noted = (page, [], x - 10, y - 10);
                SetTool(PdfTool.None);
                NoteAsked?.Invoke(string.Empty);
                break;
            case PdfTool.Check when inside:
                _file.AddInk(page, [(x - 5, y), (x - 1.5, y + 4), (x + 6, y - 6)], 1.8, "111827", Author);
                break;
            case PdfTool.Correct when inside:
                Correct(page, x, y);
                break;
            case PdfTool.Text when inside:
                WriteText(page, x, y);
                break;
            case PdfTool.Ink or PdfTool.Picture when inside:
                (_dragPage, _drag) = (page, [(x, y)]);
                e.Pointer.Capture(_sheets);
                break;
            case PdfTool.None when inside && FieldAt(page, x, y) is { } field:
                Fill(field);
                break;
            case PdfTool.None when inside && MarksOf(page).LastOrDefault(m => m.Box.Contains(x, y)) is { } mark && (mark.Kind == PdfMarkKind.Note || mark.Text.Length > 0 || !IsOverText(page, x, y)):
                Choose(mark.Id);
                if (mark.Kind == PdfMarkKind.Note || mark.Text.Length > 0)
                {
                    NoteChosen?.Invoke(mark.Id);
                }

                break;
            case PdfTool.None or PdfTool.Highlight:
                Choose(null);
                if (e.ClickCount == 2 && Tool == PdfTool.None)
                {
                    SelectWord(page, x, y);
                    break;
                }

                var place = (page, ReadingOf(page).PlaceAt(x, y));
                _anchor = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _anchor is { } kept ? kept : place;
                _caret = place;
                e.Pointer.Capture(_sheets);
                ShowSelection();
                break;
        }
    }

    /// <summary>La página sobre la que se abrió el menú contextual, desde 1.</summary>
    public int PressedPage { get; private set; } = 1;

    /// <summary>La nota, el resaltado o el dibujo elegido.</summary>
    public PdfMark? ChosenMark => _chosen is { } id ? Enumerable.Range(0, PageCount).SelectMany(p => MarksOf(p)).FirstOrDefault(m => m.Id == id) : null;

    /// <summary>Con el botón derecho: elige la marca que haya debajo; si no, la palabra, salvo que ya esté dentro de lo seleccionado.</summary>
    private void PressSecondary(int page, double x, double y)
    {
        PressedPage = page + 1;
        if (Tool != PdfTool.None)
        {
            SetTool(PdfTool.None);
        }

        if (HasSelection && SelectedParts().Any(p => p.Page == page && ReadingOf(page).Boxes(p.First, p.End, filled: true).Any(b => b.Contains(x, y))))
        {
            Choose(null);
            return;
        }

        (_anchor, _caret) = (null, null);
        var mark = MarksOf(page).LastOrDefault(m => m.Box.Contains(x, y));
        Choose(mark?.Id);
        if (mark is null && IsOverText(page, x, y))
        {
            SelectWord(page, x, y);
        }

        ShowSelection();
    }

    private void OnMove(object? sender, PointerEventArgs e)
    {
        var (page, x, y) = PageAt(e.GetPosition(_sheets));
        if (!Equals(e.Pointer.Captured, _sheets))
        {
            if (Tool == PdfTool.None)
            {
                _sheets.Cursor = FieldAt(page, x, y) is { } field ? field.Kind == PdfFieldKind.Text ? Beam : Hand
                    : MarksOf(page).Any(m => m.Kind == PdfMarkKind.Note && m.Box.Contains(x, y)) ? Hand
                    : IsOverText(page, x, y) ? Beam : Arrow;
            }

            return;
        }

        if (_drag is { } drag)
        {
            var (width, height) = _sizes[_dragPage];
            var rect = PageRect(_dragPage);
            var at = e.GetPosition(_sheets);
            drag.Add((Math.Clamp((at.X - rect.X) / Scale, 0, width), Math.Clamp((at.Y - rect.Y) / Scale, 0, height)));
            _sheets.Redraw();
        }
        else if (_anchor is not null)
        {
            _caret = (page, ReadingOf(page).PlaceAt(x, y));
            ShowSelection();
        }
    }

    private void OnRelease(object? sender, PointerReleasedEventArgs e)
    {
        if (!Equals(e.Pointer.Captured, _sheets))
        {
            return;
        }

        e.Pointer.Capture(null);
        if (_drag is { } drag)
        {
            _drag = null;
            if (Tool == PdfTool.Ink)
            {
                _file.AddInk(_dragPage, drag, InkWidth, InkColor, Author);
            }
            else if (_picture is { } picture)
            {
                _file.AddPicture(_dragPage, PictureBox(drag, picture.Width, picture.Height), picture.Pixels, picture.Width, picture.Height);
                SetTool(PdfTool.None);
            }

            _sheets.Redraw();
        }
        else if (Tool == PdfTool.Highlight && HasSelection)
        {
            HighlightSelection();
        }
    }

    /// <summary>Dónde va la imagen: en lo arrastrado, sin deformarla, o de un tamaño corriente si solo se hizo clic.</summary>
    private PdfBox PictureBox(List<(double X, double Y)> drag, int width, int height)
    {
        var ((x, y), (endX, endY)) = (drag[0], drag[^1]);
        var page = _sizes[_dragPage];
        var (left, top, across) = (Math.Min(x, endX), Math.Min(y, endY), Math.Abs(endX - x));
        across = across < 8 ? Math.Min(width * 0.75, page.Width / 3) : across;
        across = Math.Min(across, (page.Height - top) * width / height);
        return new PdfBox(left, top, left + across, top + (across * height / width));
    }

    private void RenderDrag(DrawingContext context)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        if (_picture is { } picture)
        {
            context.DrawRectangle(SelectionBrush, MarkPen, OnSheets(_dragPage, PictureBox(drag, picture.Width, picture.Height)));
            return;
        }

        var rect = PageRect(_dragPage);
        var line = new PolylineGeometry(drag.Select(p => new Point(rect.X + (p.X * Scale), rect.Y + (p.Y * Scale))), isFilled: false);
        context.DrawGeometry(null, new Pen(Brush.Parse("#" + InkColor), InkWidth * Scale, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);
    }

    // ---- Teclado ----

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !IsFocused)
        {
            return;
        }

        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.C or Key.Insert when control:
                _ = CopyAsync();
                break;
            case Key.A when control:
                SelectPage();
                break;
            case Key.Z when control && e.KeyModifiers.HasFlag(KeyModifiers.Shift):
            case Key.Y when control:
                Redo();
                break;
            case Key.Z when control:
                Undo();
                break;
            case Key.Delete or Key.Back when !ReadOnly && _chosen is { } chosen:
                RemoveNote(chosen);
                break;
            case Key.Escape when Tool != PdfTool.None:
                SetTool(PdfTool.None);
                break;
            case Key.Tab when FieldsInOrder().FirstOrDefault() is { } first:
                Fill(first);
                break;
            case Key.PageDown:
                GoToPage(_shown + 1);
                break;
            case Key.PageUp:
                GoToPage(_shown - 1);
                break;
            case Key.Home:
                GoToPage(1);
                break;
            case Key.End:
                GoToPage(PageCount);
                break;
            case Key.Down or Key.Up:
                _scroll.Offset = new Vector(_scroll.Offset.X, Math.Clamp(_scroll.Offset.Y + (e.Key == Key.Down ? 60 : -60), 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height)));
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    public async Task CopyAsync()
    {
        if (SelectedText is { Length: > 0 } text && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
            Said?.Invoke("Texto copiado.");
        }
        else
        {
            Said?.Invoke("Selecciona antes el texto que quieres copiar.");
        }
    }

    // ---- Escribir encima de la página ----

    private void Open(Control control, int page, PdfBox box, Action accept)
    {
        CloseOverlay(save: true);
        _accept = accept;

        // La hoja es blanca con cualquier tema: el cuadro también.
        var light = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Light, Child = control };

        // Lo que se señala o tiene el foco toma además los colores del tema de la app, que no miran esa variante.
        foreach (var state in new[] { string.Empty, "PointerOver", "Focused" })
        {
            light.Resources["TextControlBackground" + state] = Brushes.White;
            light.Resources["TextControlForeground" + state] = Brushes.Black;
            light.Resources["TextControlPlaceholderForeground" + state] = Brushes.DimGray;
        }

        _sheets.Put(light, page, box);
        control.LostFocus += (_, _) =>
        {
            // El menú de un cuadro (cortar, pegar) también le quita el foco: solo se cierra si se fue a otro sitio.
            Dispatcher.UIThread.Post(() =>
            {
                if (_sheets.Overlay?.Control == light && control is not ComboBox { IsDropDownOpen: true } && !control.IsKeyboardFocusWithin && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual now && TopLevel.GetTopLevel(now) == TopLevel.GetTopLevel(this))
                {
                    CloseOverlay(save: true);
                }
            });
        };
        Dispatcher.UIThread.Post(() => control.Focus(), DispatcherPriority.Loaded);
    }

    private void CloseOverlay(bool save)
    {
        if (_sheets.Overlay is null)
        {
            return;
        }

        var accept = _accept;
        _accept = null;
        _sheets.Put(null);
        if (save)
        {
            accept?.Invoke();
        }
    }

    private TextBox Writer(string text, double size, string label, bool multiline = false)
    {
        var box = new TextBox
        {
            Text = text,
            FontSize = Math.Max(6, size * Scale),
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Padding = new Thickness(2, 0),
            MinHeight = 0,
            MinWidth = 24,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            Background = Brushes.White,
            Foreground = Brushes.Black,
            CaretBrush = Brushes.Black,
            CornerRadius = default,
        };

        AutomationProperties.SetName(box, label);
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape || (e.Key == Key.Enter && !multiline))
            {
                CloseOverlay(save: e.Key == Key.Enter);
                Focus();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        return box;
    }

    private void Correct(int page, double x, double y)
    {
        if (_file.LineAt(page, x, y) is not { } line)
        {
            Said?.Invoke(IsOverText(page, x, y) ? "Esa línea no se puede corregir aquí. Usa «Rehacer como documento»." : "Haz clic en una línea de texto. Lo que es una imagen no se puede corregir.");
            return;
        }

        var box = Writer(line.Text, line.Size, "Corregir la línea");
        box.FontFamily = OfficeFonts.Family(line.Font.Monospaced ? "Courier New" : line.Font.Serif ? "Times New Roman" : "Arial");
        box.FontWeight = line.Font.Bold ? FontWeight.Bold : FontWeight.Normal;
        box.FontStyle = line.Font.Italic ? FontStyle.Italic : FontStyle.Normal;
        Open(box, page, new PdfBox(line.Box.Left - (3 / Scale), line.Box.Top - 2, line.Box.Right + 12, line.Box.Bottom + 2), () =>
        {
            if (box.Text is { } text && text != line.Text)
            {
                if (!text.All(PdfEditor.IsPlain) && !text.All(c => line.Text.Contains(c, StringComparison.Ordinal) || PdfEditor.IsPlain(c)))
                {
                    Said?.Invoke("Esa línea lleva signos que no se pueden escribir en este PDF.");
                }
                else if (!_file.CorrectLine(line, text))
                {
                    Said?.Invoke("Esa línea no se pudo corregir aquí. Usa «Rehacer como documento».");
                }
            }
        });
    }

    private void WriteText(int page, double x, double y)
    {
        const double size = 12;
        var box = Writer(string.Empty, size, "Texto nuevo", multiline: true);
        box.TextWrapping = TextWrapping.NoWrap;
        box.FontFamily = OfficeFonts.Family("Arial");
        box.PlaceholderText = "Escribe aquí";
        Open(box, page, new PdfBox(x, y - (size * 0.7), x + 120, y + (size * 0.7)), () =>
        {
            if (box.Text?.TrimEnd() is { Length: > 0 } text && !_file.AddText(page, x + (3 / Scale), y + (size * 0.35), text, size))
            {
                Said?.Invoke("Ese texto lleva signos que no se pueden escribir en un PDF.");
            }
        });
        ChangeTool(PdfTool.None);
    }

    // ---- Formulario ----

    private PdfField? FieldAt(int page, double x, double y) => HasForm ? FieldsOf(page).LastOrDefault(f => !f.IsReadOnly && f.Kind != PdfFieldKind.Other && f.Box.Contains(x, y)) : null;

    /// <summary>Los campos que se escriben o se eligen, en el orden del archivo, desde la página que se ve.</summary>
    private IEnumerable<PdfField> FieldsInOrder() =>
        !HasForm ? [] : Enumerable.Range(_shown - 1, PageCount - _shown + 1).Concat(Enumerable.Range(0, _shown - 1)).SelectMany(p => FieldsOf(p)).Where(f => !f.IsReadOnly && f.Kind is PdfFieldKind.Text or PdfFieldKind.Choice);

    /// <summary>Empieza a llenar el formulario por su primer campo. Falso si no tiene.</summary>
    public bool FillForm()
    {
        if (FieldsInOrder().FirstOrDefault() is not { } first)
        {
            return false;
        }

        SetTool(PdfTool.None);
        Reveal(first.Page, first.Box);
        Fill(first);
        return true;
    }

    public void ClearForm()
    {
        CloseOverlay(save: false);
        _file.ClearForm();
    }

    private void Fill(PdfField field)
    {
        if (field.Kind is PdfFieldKind.Check or PdfFieldKind.Radio)
        {
            _file.Toggle(field);
            return;
        }

        Reveal(field.Page, field.Box);
        if (field.Kind == PdfFieldKind.Choice)
        {
            var list = new ComboBox { ItemsSource = field.Options, SelectedItem = field.Value, FontSize = Math.Max(8, 11 * Scale), MinHeight = 0, Padding = new Thickness(4, 0), CornerRadius = default, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, Background = Brushes.White };
            AutomationProperties.SetName(list, field.Name);
            Open(list, field.Page, field.Box, () => _file.Fill(field, list.SelectedItem as string ?? field.Value));
            list.DropDownClosed += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (list.IsAttachedToVisualTree())
                {
                    CloseOverlay(save: true);
                    Focus();
                }
            });
            list.AddHandler(KeyDownEvent, (_, e) => OnFieldKey(field, e), RoutingStrategies.Tunnel);
            Dispatcher.UIThread.Post(() => list.IsDropDownOpen = list.IsAttachedToVisualTree(), DispatcherPriority.Background);
            return;
        }

        var box = Writer(field.Value, field.IsMultiline ? 11 : Math.Clamp(field.Box.Height * 0.65, 6, 12), field.Name, field.IsMultiline);
        box.MaxWidth = field.Box.Width * Scale;
        Open(box, field.Page, field.Box, () => _file.Fill(field, (box.Text ?? string.Empty).ReplaceLineEndings("\n")));
        box.AddHandler(KeyDownEvent, (_, e) => OnFieldKey(field, e), RoutingStrategies.Tunnel);
        box.SelectAll();
    }

    /// <summary>Con el tabulador se pasa al campo siguiente, y con Mayús, al anterior.</summary>
    private void OnFieldKey(PdfField field, KeyEventArgs e)
    {
        if (e.Key != Key.Tab)
        {
            return;
        }

        e.Handled = true;
        CloseOverlay(save: true);
        var fields = Enumerable.Range(0, PageCount).SelectMany(p => FieldsOf(p)).Where(f => !f.IsReadOnly && f.Kind is PdfFieldKind.Text or PdfFieldKind.Choice).ToList();
        var at = fields.FindIndex(f => f.Page == field.Page && f.Index == field.Index);
        if (fields.Count > 0)
        {
            Fill(fields[(at + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1) + fields.Count) % fields.Count]);
        }
    }

    // ---- Páginas ----

    /// <summary>Gira la página que se ve.</summary>
    /// <param name="turns">Cuántos cuartos de vuelta, a la derecha.</param>
    public void RotatePage(int turns = 1) => OnPage(page => _file.Rotate(page, turns), 0);

    /// <summary>Lleva la página que se ve antes (-1) o después (1).</summary>
    public void MovePage(int direction) => OnPage(page => _file.MovePage(page, page + direction), direction);

    /// <summary>Quita la página que se ve. Falso si es la única.</summary>
    public bool RemovePage() => OnPage(_file.RemovePage, 0);

    /// <summary>Una página en blanco después de la que se ve, o antes.</summary>
    public void AddBlankPage(bool before = false) => OnPage(page => _file.AddBlankPage(before ? page : page + 1), before ? 0 : 1);

    /// <summary>Añade las páginas de otro PDF tras la que se ve o al final; dice cuántas, o <c>null</c> si no se pudo abrir.</summary>
    public int? AddPages(byte[] pdf, bool atEnd)
    {
        int? added = null;
        var at = atEnd ? PageCount : _shown;
        CloseOverlay(save: true);
        added = _file.AddPages(pdf, at);
        if (added > 0)
        {
            GoToPage(at + 1);
        }

        return added;
    }

    /// <summary>Un PDF aparte con algunas páginas, desde 1; <c>null</c> si no se puede.</summary>
    public byte[]? Extract(IReadOnlyList<int> pages)
    {
        CloseOverlay(save: true);
        return _file.Extract([.. pages.Select(p => p - 1)]);
    }

    private bool OnPage(Func<int, bool> change, int move)
    {
        CloseOverlay(save: true);
        var page = _shown;
        if (!change(page - 1))
        {
            return false;
        }

        GoToPage(Math.Clamp(page + move, 1, PageCount));
        return true;
    }
}
