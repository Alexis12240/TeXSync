using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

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

    /// <summary>El texto lo está poniendo la app, no quien escribe.</summary>
    private bool _setting;

    public CodeEditor()
    {
        // Una hoja redondeada, como las páginas del otro lado.
        var sheet = new Border { CornerRadius = new CornerRadius(8), Margin = new Thickness(8, 6, 8, 8), ClipToBounds = true, Child = _editor };
        sheet[!Border.BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        Content = sheet;
        _editor[!FontFamilyProperty] = new DynamicResourceExtension("Code");
        _editor[!TextEditor.LineNumbersForegroundProperty] = new DynamicResourceExtension("SubBrush");
        _editor[!ForegroundProperty] = new DynamicResourceExtension("InkBrush");
        _editor.Background = Brushes.Transparent;
        _editor.TextArea.TextView.Margin = new Thickness(10, 0, 0, 0);
        foreach (var line in _editor.TextArea.LeftMargins.OfType<Avalonia.Controls.Shapes.Line>())
        {
            line.IsVisible = false;
        }

        _editor.Options.EnableHyperlinks = _editor.Options.EnableEmailHyperlinks = false;
        _editor.Options.HighlightCurrentLine = false;
        _editor.Options.IndentationSize = 2;
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.TextArea.TextView.LineTransformers.Add(new Colors(this));
        AutomationProperties.SetName(_editor.TextArea, "Código LaTeX");
        _editor.TextChanged += (_, _) =>
        {
            if (!_setting)
            {
                Written?.Invoke(this, EventArgs.Empty);
            }
        };
        _editor.TextArea.Caret.PositionChanged += (_, _) => CaretMoved?.Invoke(this, EventArgs.Empty);
        _editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => Scrolled?.Invoke(this, EventArgs.Empty);
        ActualThemeVariantChanged += (_, _) => _editor.TextArea.TextView.Redraw();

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

    public int Caret => _editor.CaretOffset;

    public string Selected => _editor.SelectedText;

    /// <summary>¿Se está escribiendo aquí?</summary>
    public bool IsWriting => IsKeyboardFocusWithin;

    public bool CanUndo => _editor.CanUndo;

    public bool CanRedo => _editor.CanRedo;

    public void Undo() => _editor.Undo();

    public void Redo() => _editor.Redo();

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
        _editor.Document.Replace(0, _editor.Document.TextLength, text);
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

    /// <summary>Desplaza el código hasta que la línea de esa posición quede arriba.</summary>
    public void ShowAtTop(int offset)
    {
        var line = _editor.Document.GetLineByOffset(Math.Clamp(offset, 0, _editor.Document.TextLength));
        _editor.ScrollToVerticalOffset(_editor.TextArea.TextView.GetVisualTopByDocumentLine(line.LineNumber));
    }

    /// <summary>Colorea cada línea: las órdenes, lo que va entre signos de dólar y los comentarios.</summary>
    private sealed class Colors(CodeEditor owner) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            var text = CurrentContext.Document.GetText(line);
            foreach (Match match in Token().Matches(text))
            {
                var (brush, italic) = match.Value[0] switch
                {
                    '%' => ("SubBrush", true),
                    '$' => ("SlidesBrush", false),
                    _ => ("LatexBrush", false),
                };
                if (match.Value is "\\%" or "\\$" or "\\\\")
                {
                    continue;
                }

                ChangeLinePart(line.Offset + match.Index, line.Offset + match.Index + match.Length, element =>
                {
                    if (owner.TryFindResource(brush, out var found) && found is IBrush color)
                    {
                        element.TextRunProperties.SetForegroundBrush(color);
                    }

                    if (italic)
                    {
                        var face = element.TextRunProperties.Typeface;
                        element.TextRunProperties.SetTypeface(new Typeface(face.FontFamily, FontStyle.Italic, face.Weight));
                    }
                });
            }
        }
    }

    [GeneratedRegex(@"\\(?:[a-zA-Z@]+\*?|.)|%.*$|\$\$?(?:\\.|[^$\\%])+\$\$?")]
    private static partial Regex Token();
}
