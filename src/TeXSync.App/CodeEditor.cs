using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using TeXSync.Formats.Latex;
using Comparison = TeXSync.Model.Comparison;

namespace TeXSync.App;

/// <summary>
/// El código LaTeX de un documento, con sus líneas numeradas y las órdenes, las fórmulas y los comentarios en su color. No sabe
/// nada del documento: avisa cuando se escribe en él y se le puede dar un texto nuevo sin que pierda el sitio.
/// </summary>
internal sealed partial class CodeEditor : UserControl
{
    private readonly TextEditor _editor = new()
    {
        ShowLineNumbers = true,
        FontSize = 14,
        Padding = new Thickness(6, 10, 10, 10),
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        WordWrap = true,
    };

    private readonly Border _sheet;
    private readonly ContentControl _below = new() { IsVisible = false };

    /// <summary>La comparación que se enseña, línea por línea; vacía si es un código corriente.</summary>
    private IReadOnlyList<Comparison.Line> _diff = [];
    private int[] _numbers = [];

    /// <summary>El texto lo está poniendo la app, no quien escribe.</summary>
    private bool _setting;

    public CodeEditor()
    {
        // Una hoja redondeada, como las páginas del otro lado.
        var sheet = new Border { CornerRadius = new CornerRadius(8), Margin = new Thickness(8, 6, 8, 8), ClipToBounds = true, Child = _editor };
        _sheet = sheet;
        DockPanel.SetDock(_below, Dock.Bottom);
        Content = new DockPanel { Children = { _below, sheet } };
        LetterFamily = null;
        _editor.Background = Brushes.Transparent;
        _editor.TextArea.TextView.Margin = new Thickness(6, 0, 0, 0);
        foreach (var line in _editor.TextArea.LeftMargins.OfType<Avalonia.Controls.Shapes.Line>())
        {
            line.IsVisible = false;
        }

        _editor.Options.EnableHyperlinks = _editor.Options.EnableEmailHyperlinks = false;
        _editor.Options.HighlightCurrentLine = false;
        _editor.Options.IndentationSize = 2;
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.TextArea.TextView.LineTransformers.Add(new Colors(this));
        _editor.TextArea.TextView.BackgroundRenderers.Add(new Guides(this));
        _editor.TextArea.TextView.BackgroundRenderers.Add(new Comments(this));
        _editor.TextArea.TextView.BackgroundRenderers.Add(new Underlines(this));
        _editor.TextArea.TextView.PointerHover += (_, e) => ShowProblem(e.GetPosition(_editor.TextArea.TextView));
        _editor.TextArea.TextView.PointerHoverStopped += (_, _) => HideProblem();
        PointerPressed += (_, _) => HideProblem();
        _editor.TextArea.TextView.PointerPressed += (_, e) => PressSecondary(e);
        _editor.TextArea.TextView.BackgroundRenderers.Insert(0, new Differences(this));
        Recolor();
        AutomationProperties.SetName(_editor.TextArea, "Código LaTeX");
        _editor.TextChanged += (_, _) =>
        {
            TextShown?.Invoke(this, EventArgs.Empty);
            if (!_setting)
            {
                Written?.Invoke(this, EventArgs.Empty);
            }
        };
        _editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background); // La raya del entorno del cursor.
            CaretMoved?.Invoke(this, EventArgs.Empty);
        };
        _editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => Scrolled?.Invoke(this, EventArgs.Empty);
        AppTheme.Follow(this, Recolor);

        // Los atajos de siempre escriben su orden.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (ReadOnly || e.KeyModifiers != KeyModifiers.Control)
            {
                return;
            }

            e.Handled = true;
            switch (e.Key)
            {
                case Key.B:
                    Wrap("\\textbf{", "}");
                    break;
                case Key.I:
                    Wrap("\\textit{", "}");
                    break;
                case Key.U:
                    Wrap("\\underline{", "}");
                    break;
                case Key.Divide or Key.Oem2:
                    ToggleComment();
                    break;
                default:
                    e.Handled = false;
                    break;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        // Ctrl + rueda cambia el tamaño de la letra, como el zoom de las páginas.
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Delta.Y != 0)
            {
                LetterSize += e.Delta.Y > 0 ? 1 : -1;
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>Se produce al escribir en él, no al ponerle un texto con <see cref="Show"/>.</summary>
    public event EventHandler? Written;

    /// <summary>Se produce cuando cambia el texto, lo escriba alguien o lo ponga la app.</summary>
    public event EventHandler? TextShown;

    public event EventHandler? CaretMoved;

    public event EventHandler? Scrolled;

    public string Text => _editor.Document.Text;

    public bool ReadOnly
    {
        get => _editor.IsReadOnly;
        set => _editor.IsReadOnly = value;
    }

    public double LetterSize
    {
        get => _editor.FontSize;
        set => _editor.FontSize = Math.Clamp(value, 8, 40);
    }

    /// <summary>La letra del código; <c>null</c>, la de TeXSync.</summary>
    public FontFamily? LetterFamily
    {
        set
        {
            if (value is null)
            {
                _editor[!FontFamilyProperty] = new DynamicResourceExtension("Code");
            }
            else
            {
                _editor.FontFamily = value;
            }
        }
    }

    public int Caret => _editor.CaretOffset;

    public string Selected => _editor.SelectedText;

    /// <summary>La línea de un punto del código.</summary>
    public string LineAt(int offset)
    {
        var line = _editor.Document.GetLineByOffset(Math.Clamp(offset, 0, _editor.Document.TextLength));
        return _editor.Document.GetText(line);
    }

    /// <summary>Los tramos comentados, que se ven resaltados; el elegido, más.</summary>
    public IReadOnlyList<(int Start, int Length, bool Current)> Commented
    {
        get;
        set
        {
            if (!field.SequenceEqual(value))
            {
                field = value;
                _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
            }
        }
    } = [];

    /// <summary>Lo que va debajo del código, en el mismo lado; <c>null</c>, nada.</summary>
    public Control? Below
    {
        get => _below.Content as Control;
        set
        {
            _below.Content = value;
            _below.IsVisible = value is not null;
        }
    }

    /// <summary>Los trozos con algo que revisar: van subrayados, y al pasar por encima se dice qué es.</summary>
    public IReadOnlyList<(int Start, int Length, LatexSeverity Severity, string Title)> Problems
    {
        get;
        set
        {
            field = value;
            _marks = new TextSegmentCollection<Problem>(_editor.Document);
            foreach (var (start, length, severity, title) in value)
            {
                if (start + length <= _editor.Document.TextLength)
                {
                    _marks.Add(new Problem(severity, title) { StartOffset = start, Length = length });
                }
            }

            _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        }
    } = [];

    /// <summary>Un trozo subrayado, que se mueve con el texto mientras se escribe.</summary>
    private sealed class Problem(LatexSeverity severity, string title) : TextSegment
    {
        public LatexSeverity Severity => severity;

        public string Title => title;
    }

    private TextSegmentCollection<Problem>? _marks;

    /// <summary>Con el botón derecho el cursor va donde se pulsó, salvo dentro de lo seleccionado: sobre eso se abre el menú.</summary>
    private void PressSecondary(PointerPressedEventArgs e)
    {
        var view = _editor.TextArea.TextView;
        if (!e.GetCurrentPoint(view).Properties.IsRightButtonPressed || view.GetPosition(e.GetPosition(view) + view.ScrollOffset) is not { } position)
        {
            return;
        }

        var at = _editor.Document.GetOffset(position.Location);
        if (at < _editor.SelectionStart || at > _editor.SelectionStart + _editor.SelectionLength)
        {
            _editor.Select(at, 0);
            _editor.CaretOffset = at;
        }

        FocusText();
    }

    private void ShowProblem(Point point)
    {
        var view = _editor.TextArea.TextView;
        if (view.GetPosition(point + view.ScrollOffset) is { } position && _marks?.FindSegmentsContaining(_editor.Document.GetOffset(position.Location)).MinBy(p => p.Severity) is { } problem)
        {
            ToolTip.SetTip(_editor, problem.Title);
            ToolTip.SetIsOpen(_editor, true);
        }
    }

    private void HideProblem()
    {
        ToolTip.SetIsOpen(_editor, false);
        ToolTip.SetTip(_editor, null);
    }

    /// <summary>¿Se está escribiendo aquí?</summary>
    public bool IsWriting => IsKeyboardFocusWithin;

    public bool CanUndo => _shared?.Text.CanUndo ?? _editor.CanUndo;

    public bool CanRedo => _shared?.Text.CanRedo ?? _editor.CanRedo;

    public void Undo() => Replay(_shared is null ? null : _shared.Undo, _editor.Undo);

    public void Redo() => Replay(_shared is null ? null : _shared.Redo, _editor.Redo);

    public void Cut() => _editor.Cut();

    public void Copy() => _editor.Copy();

    public void Paste() => _editor.Paste();

    public void SelectAll() => _editor.SelectAll();

    public void FocusText() => _editor.TextArea.Focus();

    /// <summary>
    /// Cambia el texto por <paramref name="text"/> tocando solo el trozo distinto, para que el cursor, la selección y lo que se
    /// ve sigan en su sitio. Con <paramref name="fresh"/> es otro documento: empieza arriba y sin historial.
    /// </summary>
    /// <returns>Dónde acaba lo que cambió; <c>null</c> si era igual.</returns>
    public int? Show(string text, bool fresh = false)
    {
        var old = _editor.Document.Text;
        if (old == text)
        {
            return null;
        }

        _setting = true;
        try
        {
            if (fresh)
            {
                _editor.Document = new TextDocument(text);
                _editor.ScrollToHome();
                return 0;
            }

            var start = 0;
            var limit = Math.Min(old.Length, text.Length);
            while (start < limit && old[start] == text[start])
            {
                start++;
            }

            var tail = 0;
            while (tail < limit - start && old[^(tail + 1)] == text[^(tail + 1)])
            {
                tail++;
            }

            _editor.Document.Replace(start, old.Length - start - tail, text[start..^tail]);
            return text.Length - tail;
        }
        finally
        {
            _setting = false;
        }
    }

    /// <summary>Pone lo seleccionado entre <paramref name="before"/> y <paramref name="after"/>, o quita los dos si ya estaba así.</summary>
    public void Wrap(string before, string after)
    {
        var (start, length) = (_editor.SelectionStart, _editor.SelectionLength);
        var document = _editor.Document;
        if (start >= before.Length && start + length + after.Length <= document.TextLength
            && document.GetText(start - before.Length, before.Length) == before && document.GetText(start + length, after.Length) == after)
        {
            document.Replace(start - before.Length, before.Length + length + after.Length, document.GetText(start, length));
            _editor.Select(start - before.Length, length);
        }
        else
        {
            document.Replace(start, length, before + document.GetText(start, length) + after);
            _editor.Select(start + before.Length, length);
        }

        Reveal(_editor.CaretOffset);
        FocusText();
    }

    /// <summary>
    /// Inserta un bloque en sus propias líneas; lo seleccionado va donde está <c>|</c> y ahí queda el cursor.
    /// </summary>
    public void InsertBlock(string template)
    {
        var document = _editor.Document;
        if (BodyOffset(document.Text, _editor.SelectionStart, template.StartsWith("\\begin{figure}", StringComparison.Ordinal)) is var place && place != _editor.SelectionStart)
        {
            _editor.Select(place, 0);
        }

        var selected = _editor.SelectedText;
        var line = document.GetLineByOffset(_editor.SelectionStart);
        var blank = string.IsNullOrWhiteSpace(document.GetText(line.Offset, line.Length));
        var at = selected.Length > 0 || blank ? _editor.SelectionStart : line.EndOffset;
        var newLine = line.DelimiterLength == 2 ? "\r\n" : "\n";
        var text = template.ReplaceLineEndings(newLine);
        var mark = text.IndexOf('|', StringComparison.Ordinal);
        text = (blank || selected.Length > 0 ? string.Empty : newLine) + text.Remove(mark, 1).Insert(mark, selected);
        mark += (blank || selected.Length > 0 ? 0 : newLine.Length) + selected.Length;
        document.Replace(at, selected.Length, text);
        _editor.Select(at + mark, 0);
        _editor.CaretOffset = at + mark;
        Reveal(at + mark);
        FocusText();
    }

    /// <summary>
    /// Dónde cabe un bloque pedido en <paramref name="offset"/>: antes de <c>\begin{document}</c> (un documento recién abierto) o
    /// después de su final no saldría en el PDF, y una figura no puede ir dentro de otra.
    /// </summary>
    private static int BodyOffset(string text, int offset, bool figure)
    {
        const string Begin = "\\begin{document}";
        const string Title = "\\maketitle";
        const string EndFigure = "\\end{figure}";
        var begin = text.IndexOf(Begin, StringComparison.Ordinal);
        if (begin >= 0 && offset < begin + Begin.Length)
        {
            var title = text.IndexOf(Title, begin, StringComparison.Ordinal);
            return title >= 0 ? title + Title.Length : begin + Begin.Length;
        }

        if (begin >= 0 && text.IndexOf("\\end{document}", begin, StringComparison.Ordinal) is >= 0 and var end && offset >= end)
        {
            return end > 0 ? end - 1 : end;
        }

        return figure && offset > 0 && text.LastIndexOf("\\begin{figure", offset - 1, StringComparison.Ordinal) is >= 0 and var open
            && text.IndexOf(EndFigure, open, StringComparison.Ordinal) is >= 0 and var close && close >= offset ? close + EndFigure.Length : offset;
    }

    /// <summary>Cambia un trozo, como si se escribiera.</summary>
    public void Replace(int start, int length, string text)
    {
        _editor.Document.Replace(start, length, text);
        _editor.CaretOffset = start + text.Length;
    }

    /// <summary>Cambia el texto entero como un paso que se puede deshacer, y cuenta como escrito.</summary>
    public void Rewrite(string text)
    {
        var line = _editor.TextArea.Caret.Line;
        ReplaceDifferent(text);
        _editor.TextArea.Caret.Line = Math.Min(line, _editor.Document.LineCount);
        FocusText();
    }

    /// <summary>Convierte en comentario las líneas seleccionadas, o les quita el <c>%</c> si ya lo son.</summary>
    public void ToggleComment()
    {
        var document = _editor.Document;
        var first = document.GetLineByOffset(_editor.SelectionStart).LineNumber;
        var last = document.GetLineByOffset(_editor.SelectionStart + _editor.SelectionLength).LineNumber;
        var lines = Enumerable.Range(first, last - first + 1).Select(document.GetLineByNumber).ToList();
        var commented = lines.TrueForAll(l => l.Length == 0 || document.GetText(l.Offset, l.Length).TrimStart().StartsWith('%'));
        using (document.RunUpdate())
        {
            foreach (var line in lines.Where(l => l.Length > 0).Reverse<DocumentLine>())
            {
                if (!commented)
                {
                    document.Insert(line.Offset, "% ");
                    continue;
                }

                var at = document.IndexOf('%', line.Offset, line.Length);
                document.Remove(at, at + 1 < line.EndOffset && document.GetCharAt(at + 1) == ' ' ? 2 : 1);
            }
        }

        FocusText();
    }

    /// <summary>Selecciona un trozo y lo enseña.</summary>
    public void Select(int start, int length)
    {
        start = Math.Clamp(start, 0, _editor.Document.TextLength);
        _editor.Select(start, Math.Min(length, _editor.Document.TextLength - start));
        Reveal(start);
    }

    /// <summary>Desplaza el código hasta que se vea esa posición, sin mover el cursor.</summary>
    public void Reveal(int offset)
    {
        var location = _editor.Document.GetLocation(Math.Clamp(offset, 0, _editor.Document.TextLength));
        Dispatcher.UIThread.Post(() => _editor.ScrollTo(Math.Min(location.Line, _editor.Document.LineCount), location.Column), DispatcherPriority.Loaded);
    }

    /// <summary>La posición de la primera línea que se ve.</summary>
    public int TopOffset
    {
        get
        {
            var view = _editor.TextArea.TextView;
            return view.GetDocumentLineByVisualTop(view.ScrollOffset.Y) is { } line ? line.Offset : 0;
        }
    }

    /// <summary>Cuánto se ha avanzado, de 0 a 1.</summary>
    public double Progress
    {
        get => Scroller is { } scroll && scroll.Extent.Height - scroll.Viewport.Height is > 1 and var room ? Math.Clamp(scroll.Offset.Y / room, 0, 1) : 0;
        set
        {
            if (Scroller is { } scroll)
            {
                scroll.Offset = new Vector(0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height) * value);
            }
        }
    }

    // ScrollToVerticalOffset de AvaloniaEdit no hace nada.
    private ScrollViewer? Scroller => _editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    /// <summary>Desplaza el código hasta que la línea de esa posición quede arriba.</summary>
    public void ShowAtTop(int offset)
    {
        var line = _editor.Document.GetLineByOffset(Math.Clamp(offset, 0, _editor.Document.TextLength));
        if (Scroller is { } scroll)
        {
            scroll.Offset = new Vector(0, _editor.TextArea.TextView.GetVisualTopByDocumentLine(line.LineNumber));
        }
    }

    /// <summary>La jerarquía del texto de ahora; se calcula una vez por cambio.</summary>
    private CodeOutline Outline
    {
        get
        {
            var version = _editor.Document.Version;
            if (field is null || !ReferenceEquals(version, _outlined))
            {
                _outlined = version;
                field = CodeOutline.Of(_editor.Document.Text);
            }

            return field;
        }
    }

    private AvaloniaEdit.Document.ITextSourceVersion? _outlined;

    /// <summary>Vuelve a dibujar el código con los colores de la configuración.</summary>
    public void Recolor()
    {
        var theme = CodeColors.Current;
        _sheet.Background = new SolidColorBrush(theme.Ground);
        _editor.Foreground = new SolidColorBrush(theme.Ink);
        _editor.LineNumbersForeground = new SolidColorBrush(theme.Comment, 0.8);
        _editor.TextArea.CaretBrush = _editor.Foreground;
        _editor.TextArea.TextView.Redraw();
        foreach (var margin in _editor.TextArea.LeftMargins)
        {
            margin.InvalidateVisual();
        }
    }

    /// <summary>Enseña lo que cambió de un código a otro: lo quitado y lo añadido, en su sitio, con los colores del juego elegido.</summary>
    public void ShowChanges(string before, string after)
    {
        _diff = Comparison.Lines(before, after);
        var number = 0;
        _numbers = [.. _diff.Select(l => l.Kind < 0 ? 0 : ++number)];
        _editor.ShowLineNumbers = false;
        _editor.TextArea.TextView.Margin = default;
        _editor.Padding = new Thickness(0, 10, 0, 10);
        if (!_editor.TextArea.LeftMargins.OfType<DifferenceMargin>().Any())
        {
            _editor.TextArea.LeftMargins.Insert(0, new DifferenceMargin(this));
        }

        Show(string.Join('\n', _diff.Select(l => l.Text)), fresh: true);
        Recolor();
        if (_diff.ToList().FindIndex(l => l.Kind != 0) is > 3 and var first)
        {
            var offset = _editor.Document.GetLineByNumber(first - 2).Offset;
            Dispatcher.UIThread.Post(() => ShowAtTop(offset), DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// Colorea cada línea: las órdenes, lo que va entre signos de dólar y los comentarios, y encima lo que abre o cierra un
    /// nivel, con el color de ese nivel.
    /// </summary>
    private sealed class Colors(CodeEditor owner) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            var text = CurrentContext.Document.GetText(line);
            foreach (Match match in Token().Matches(text))
            {
                if (match.Value is "\\%" or "\\$" or "\\\\")
                {
                    continue;
                }

                var part = match.Value[0] switch { '%' => 2, '$' => 1, _ => 0 };
                Paint(line.Offset + match.Index, match.Length, new SolidColorBrush(CodeColors.Part(part)), italic: part == 2);
            }

            if (!Settings.CodeLevels || owner._diff.Count > 0)
            {
                return;
            }

            foreach (var mark in owner.Outline.Marks.Between(line.Offset, line.EndOffset))
            {
                Paint(mark.Start, Math.Min(mark.Length, line.EndOffset - mark.Start), new SolidColorBrush(CodeColors.Level(mark.Level)), bold: mark.IsHeading);
            }
        }

        private void Paint(int start, int length, IBrush? brush, bool italic = false, bool bold = false) => ChangeLinePart(start, start + length, element =>
        {
            if (brush is not null)
            {
                element.TextRunProperties.SetForegroundBrush(brush);
            }

            if (italic || bold)
            {
                var face = element.TextRunProperties.Typeface;
                element.TextRunProperties.SetTypeface(new Typeface(face.FontFamily, italic ? FontStyle.Italic : face.Style, bold ? FontWeight.Bold : face.Weight));
            }
        });
    }

    /// <summary>Las rayas de la sangría: finas y del mismo gris, con la del entorno donde está el cursor un poco más visible.</summary>
    private sealed class Guides(CodeEditor owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (!Settings.CodeGuides || !textView.VisualLinesValid || owner._diff.Count > 0)
            {
                return;
            }

            var outline = owner.Outline;
            var caret = owner._editor.TextArea.Caret.Line - 1;
            var (first, last, inner) = outline.Around(caret);
            var ink = CodeColors.Current.Comment;
            foreach (var line in textView.VisualLines)
            {
                var number = line.FirstDocumentLine.LineNumber - 1;
                var text = textView.Document.GetText(line.FirstDocumentLine);
                var indent = text.TakeWhile(c => c is ' ' or '\t').Sum(c => c == '\t' ? textView.Options.IndentationSize : 1);
                for (var i = 0; i * outline.IndentUnit < indent && i < outline.Environments.ElementAtOrDefault(number); i++)
                {
                    var current = i == inner && number >= first && number <= last;
                    var x = Math.Round((i * outline.IndentUnit * textView.WideSpaceWidth) - textView.HorizontalOffset) + 0.5;
                    drawingContext.FillRectangle(new SolidColorBrush(ink, current ? 0.75 : 0.22), new Rect(x, line.VisualTop - textView.VerticalOffset, 1, line.Height));
                }
            }
        }
    }

    /// <summary>Las ondas bajo lo que hay que revisar, del color de lo grave que es.</summary>
    private sealed class Underlines(CodeEditor owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (owner._marks is not { Count: > 0 } marks || textView is not { VisualLinesValid: true, VisualLines: { Count: > 0 } lines })
            {
                return;
            }

            var start = lines[0].FirstDocumentLine.Offset;
            foreach (var mark in marks.FindOverlappingSegments(start, lines[^1].LastDocumentLine.EndOffset - start))
            {
                var pen = new Pen(new SolidColorBrush(CodeColors.Problem(mark.Severity)), 1.2);
                foreach (var box in BackgroundGeometryBuilder.GetRectsForSegment(textView, mark))
                {
                    var wave = new StreamGeometry();
                    using (var line = wave.Open())
                    {
                        var (x, y, up) = (box.Left, box.Bottom - 1, true);
                        line.BeginFigure(new Point(x, y), isFilled: false);
                        for (; x < Math.Max(box.Right, box.Left + 6); up = !up)
                        {
                            x += 2.5;
                            line.LineTo(new Point(x, y - (up ? 2.5 : 0)));
                        }
                    }

                    drawingContext.DrawGeometry(null, pen, wave);
                }
            }
        }
    }

    /// <summary>Los fondos de una comparación: la línea entera y, más fuerte, lo que cambió en ella.</summary>
    private sealed class Differences(CodeEditor owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (owner._diff.Count == 0 || !textView.VisualLinesValid)
            {
                return;
            }

            var theme = CodeColors.Current;
            foreach (var line in textView.VisualLines)
            {
                if (owner._diff.ElementAtOrDefault(line.FirstDocumentLine.LineNumber - 1) is not { Kind: not 0 } change)
                {
                    continue;
                }

                var ground = change.Kind > 0 ? theme.Added : theme.Removed;
                drawingContext.FillRectangle(new SolidColorBrush(ground), new Rect(0, line.VisualTop - textView.VerticalOffset, textView.Bounds.Width, line.Height));
                foreach (var (start, length) in change.Changed)
                {
                    var builder = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 2 };
                    builder.AddSegment(textView, new TextSegment { StartOffset = line.FirstDocumentLine.Offset + start, Length = length });
                    if (builder.CreateGeometry() is { } shape)
                    {
                        drawingContext.DrawGeometry(new SolidColorBrush(CodeColors.Strong(ground, theme)), null, shape);
                    }
                }
            }
        }
    }

    /// <summary>El margen de una comparación: el número de la línea en la versión que se mira y el signo de lo que le pasó.</summary>
    private sealed class DifferenceMargin(CodeEditor owner) : AvaloniaEdit.Editing.AbstractMargin
    {
        protected override Size MeasureOverride(Size availableSize) => new(owner._editor.FontSize * 4.2, 0);

        protected override void OnTextViewVisualLinesChanged() => InvalidateVisual();

        public override void Render(DrawingContext context)
        {
            if (TextView is not { VisualLinesValid: true } view)
            {
                return;
            }

            var theme = CodeColors.Current;
            foreach (var line in view.VisualLines)
            {
                if (owner._diff.ElementAtOrDefault(line.FirstDocumentLine.LineNumber - 1) is not { } change)
                {
                    continue;
                }

                var top = line.VisualTop - view.VerticalOffset;
                if (change.Kind != 0)
                {
                    context.FillRectangle(new SolidColorBrush(change.Kind > 0 ? theme.Added : theme.Removed), new Rect(0, top, Bounds.Width, line.Height));
                }

                var number = change.Kind < 0 ? string.Empty : owner._numbers[line.FirstDocumentLine.LineNumber - 1].ToString(CultureInfo.InvariantCulture);
                Write(number, theme.Comment, t => (owner._editor.FontSize * 2.6) - t.Width);
                Write(change.Kind switch { > 0 => "+", < 0 => "−", _ => string.Empty }, theme.Ink, _ => owner._editor.FontSize * 3.1);

                void Write(string text, Color color, Func<FormattedText, double> left)
                {
                    var written = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(owner._editor.FontFamily), owner._editor.FontSize, new SolidColorBrush(color));
                    context.DrawText(written, new Point(left(written), top));
                }
            }
        }
    }

    /// <summary>Resalta lo comentado, como en la página.</summary>
    private sealed class Comments(CodeEditor owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (!textView.VisualLinesValid)
            {
                return;
            }

            foreach (var (start, length, current) in owner.Commented.Where(c => c.Start + c.Length <= textView.Document.TextLength))
            {
                var builder = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 2 };
                builder.AddSegment(textView, new TextSegment { StartOffset = start, Length = length });
                if (builder.CreateGeometry() is { } shape)
                {
                    drawingContext.DrawGeometry(new SolidColorBrush(Color.Parse("#F5B301"), current ? 0.6 : 0.26), null, shape);
                }
            }
        }
    }

    [GeneratedRegex(@"\\(?:[a-zA-Z@]+\*?|.)|%.*$|\$\$?(?:\\.|[^$\\%])+\$\$?")]
    private static partial Regex Token();
}
