using System.Buffers;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using TeXSync.Formats.Latex;

namespace TeXSync.App;

/// <summary>
/// Lo que se ofrece mientras se escribe código: órdenes, entornos, etiquetas, fuentes y archivos, en una lista junto al cursor.
/// El teclado sigue en el código; la lista solo se lleva las flechas, Intro, Tab y Esc mientras se ve.
/// </summary>
internal sealed partial class CodeEditor
{
    private readonly ListBox _suggestions = new() { MaxHeight = 264, Width = 400, Padding = new Thickness(4), Focusable = false, Background = Brushes.Transparent };
    private readonly Popup _suggesting = new() { Placement = PlacementMode.AnchorAndGravity, PlacementAnchor = PopupAnchor.BottomLeft, PlacementGravity = PopupGravity.BottomRight, PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideX, HorizontalOffset = -18 };

    /// <summary>Lo que cabe donde se está escribiendo; se pide una vez y luego solo se filtra.</summary>
    private LatexCompletions? _offer;

    /// <summary>Las llaves que puso la app y están por llenar, en orden: Tab va de una a otra.</summary>
    private readonly List<TextAnchor> _holes = [];

    /// <summary>Lo que termina una palabra que se está completando.</summary>
    private static readonly SearchValues<char> NotTyped = SearchValues.Create("{}\\\n\r%,");

    /// <summary>La app está escribiendo lo elegido.</summary>
    private bool _completing;

    /// <summary>Qué se puede escribir en un sitio del código; <c>null</c>, no se ofrece nada.</summary>
    public Func<string, int, LatexCompletions?>? Suggest { get; set; }

    internal bool IsSuggesting => _suggesting.IsOpen;

    internal IReadOnlyList<LatexSuggestion> Suggested => [.. _suggestions.Items.OfType<LatexSuggestion>()];

    private void BuildCompletion()
    {
        _suggestions.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(PaddingProperty, new Thickness(8, 4)), new Setter(MinHeightProperty, 0.0), new Setter(CornerRadiusProperty, new CornerRadius(6)) },
        });
        foreach (var state in new[] { ":selected", ":selected:pointerover", ":selected:focus" })
        {
            _suggestions.Styles.Add(new Style(x => state.Split(':', StringSplitOptions.RemoveEmptyEntries).Aggregate(x.OfType<ListBoxItem>(), (s, c) => s.Class(":" + c)).Template().OfType<ContentPresenter>())
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension("PickBrush")), new Setter(ContentPresenter.ForegroundProperty, new DynamicResourceExtension("InkBrush")) },
            });
        }

        // El margen deja sitio a la sombra.
        var card = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = _suggestions, Margin = new Thickness(10, 2, 10, 14), BoxShadow = BoxShadows.Parse("0 4 12 0 #30000000") };
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("LineBrush");
        card[!Avalonia.Controls.Documents.TextElement.ForegroundProperty] = new DynamicResourceExtension("InkBrush");
        _suggesting.Child = card;
        _suggesting.PlacementTarget = _editor.TextArea.TextView;
        _suggestions.ItemTemplate = new FuncDataTemplate<LatexSuggestion>((s, _) => s is null ? null : Row(s));
        AutomationProperties.SetName(_suggestions, "Sugerencias");
        ((DockPanel)Content!).Children.Insert(0, _suggesting);

        // Se elige al soltar, como en un menú. El foco no sale del código.
        _suggestions.AddHandler(PointerPressedEvent, (_, e) => e.PreventGestureRecognition(), RoutingStrategies.Tunnel);
        _suggestions.Tapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            {
                Complete();
                FocusText();
            }
        };

        var area = _editor.TextArea;
        area.TextEntering += (_, e) =>
        {
            // La llave que cierra ya la puso la app: se pasa por encima.
            if (e.Text == "}" && !ReadOnly && _holes.Exists(h => !h.IsDeleted && h.Offset == _editor.CaretOffset) && CharAt(_editor.CaretOffset) == '}')
            {
                _editor.CaretOffset++;
                CloseSuggestions();
                e.Handled = true;
            }
        };
        area.TextEntered += (_, e) =>
        {
            if (e.Text is { Length: 1 } text && (char.IsAsciiLetter(text[0]) || text[0] is '\\' or '{' or ',' || _suggesting.IsOpen))
            {
                OfferSuggestions(asked: false);
            }
        };
        area.Caret.PositionChanged += (_, _) =>
        {
            if (!_completing && _suggesting.IsOpen)
            {
                Refilter();
            }
        };
        area.LostFocus += (_, _) => CloseSuggestions();
        area.TextView.ScrollOffsetChanged += (_, _) => CloseSuggestions();
        DetachedFromVisualTree += (_, _) => CloseSuggestions();
        AddHandler(KeyDownEvent, PressForCompletion, RoutingStrategies.Tunnel);
    }

    private char CharAt(int offset) => offset >= 0 && offset < _editor.Document.TextLength ? _editor.Document.GetCharAt(offset) : '\0';

    private void PressForCompletion(object? sender, KeyEventArgs e)
    {
        if (ReadOnly || Suggest is null || e.Handled || !_editor.TextArea.IsKeyboardFocusWithin)
        {
            return;
        }

        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.Control })
        {
            OfferSuggestions(asked: true);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (_suggesting.IsOpen)
        {
            const int page = 7;
            e.Handled = true;
            switch (e.Key)
            {
                case Key.Down:
                    Move(1, wraps: true);
                    return;
                case Key.Up:
                    Move(-1, wraps: true);
                    return;
                case Key.PageDown:
                    Move(page, wraps: false);
                    return;
                case Key.PageUp:
                    Move(-page, wraps: false);
                    return;
                case Key.Escape:
                    CloseSuggestions();
                    return;
                case Key.Tab:
                    Complete();
                    return;
                case Key.Enter when !IsWritten:
                    Complete();
                    return;
            }

            e.Handled = false;
        }

        switch (e.Key)
        {
            case Key.Enter when _editor.SelectionLength == 0 && LatexCompletion.EndFor(Text, _editor.CaretOffset) is { } end:
                CloseSuggestions();
                Write(_editor.CaretOffset, 0, $"\n  |\n{end}");
                e.Handled = true;
                break;
            case Key.Tab when _editor.SelectionLength == 0 && NextHole() is { } next:
                CloseSuggestions();
                _editor.CaretOffset = next;
                e.Handled = true;
                OfferSuggestions(asked: false);
                break;
        }
    }

    /// <summary>Lo elegido ya está escrito entero, sin nada que añadir: Intro es un renglón nuevo.</summary>
    private bool IsWritten => _offer is { } offer && _suggestions.SelectedItem is LatexSuggestion { Code: var code } && _editor.Document.GetText(offer.Start, _editor.CaretOffset - offer.Start) == code && !NeedsBrace(offer);

    private void Move(int by, bool wraps)
    {
        var count = _suggestions.ItemCount;
        var at = _suggestions.SelectedIndex + by;
        _suggestions.SelectedIndex = wraps ? (at + count) % count : Math.Clamp(at, 0, count - 1);
        _suggestions.ScrollIntoView(_suggestions.SelectedIndex);
    }

    /// <param name="asked">Con Ctrl+Espacio: se enseña aunque no se haya escrito nada.</param>
    private void OfferSuggestions(bool asked)
    {
        if (ReadOnly || Suggest is null || _editor.SelectionLength > 0)
        {
            return;
        }

        if (_offer is not null && _suggesting.IsOpen)
        {
            Refilter();
            if (_suggesting.IsOpen)
            {
                return;
            }
        }

        _offer = Suggest(Text, _editor.CaretOffset);
        if (_offer is null || (!asked && _offer is { Typed.Length: 0 } && CharAt(_editor.CaretOffset - 1) is not ('\\' or '{' or ',' or ' ')))
        {
            CloseSuggestions();
            return;
        }

        Refilter();
        if (_offer is not null && !_suggesting.IsOpen && _suggestions.ItemCount > 0)
        {
            Place(_offer.Start);
            _suggesting.IsOpen = true;
        }
    }

    /// <summary>Deja lo que encaja con lo escrito; si ya no se está en el mismo sitio, o no queda nada, se cierra.</summary>
    private void Refilter()
    {
        var caret = _editor.CaretOffset;
        if (_offer is not { } offer || caret < offer.Start || _editor.Document.GetText(offer.Start, caret - offer.Start) is not { Length: < 80 } typed || typed.AsSpan().ContainsAny(NotTyped))
        {
            CloseSuggestions();
            return;
        }

        var matching = typed.Any(c => !char.IsAsciiLetter(c)) && offer.All.FirstOrDefault()?.Kind == LatexSuggestionKind.Command ? [] : offer.Matching(typed);
        if (matching.IsEmpty)
        {
            CloseSuggestions();
            return;
        }

        _suggestions.ItemsSource = matching;
        _suggestions.SelectedIndex = 0;
        _suggestions.ScrollIntoView(0);
    }

    private void Place(int offset)
    {
        var view = _editor.TextArea.TextView;
        view.EnsureVisualLines();
        var at = new AvaloniaEdit.TextViewPosition(_editor.Document.GetLocation(offset));
        var (top, bottom) = (view.GetVisualPosition(at, VisualYPosition.LineTop) - view.ScrollOffset, view.GetVisualPosition(at, VisualYPosition.LineBottom) - view.ScrollOffset);
        _suggesting.PlacementRect = new Rect(Math.Max(0, top.X), top.Y, 1, bottom.Y - top.Y + 4);
    }

    private void CloseSuggestions()
    {
        _offer = null;
        _suggesting.IsOpen = false;
    }

    /// <summary>A lo que va entre llaves le falta la que cierra.</summary>
    private bool NeedsBrace(LatexCompletions offer) =>
        _suggestions.SelectedItem is LatexSuggestion { Kind: not LatexSuggestionKind.Command } && offer.Start <= _editor.CaretOffset && CharAt(WordEnd()) is not ('}' or ',');

    /// <summary>Hasta dónde sigue la palabra donde está el cursor: se reemplaza entera.</summary>
    private int WordEnd()
    {
        var end = _editor.CaretOffset;
        var command = _offer?.All.FirstOrDefault()?.Kind == LatexSuggestionKind.Command;
        while (command ? char.IsAsciiLetter(CharAt(end)) : char.IsLetterOrDigit(CharAt(end)) || CharAt(end) is '-' or '_' or ':' or '.' or '/' or '*')
        {
            end++;
        }

        return end;
    }

    /// <summary>Escribe lo elegido en lugar de lo que se llevaba escrito.</summary>
    internal void Complete()
    {
        if (_offer is not { } offer || _suggestions.SelectedItem is not LatexSuggestion chosen)
        {
            CloseSuggestions();
            return;
        }

        var end = WordEnd();
        var code = chosen.Code;
        var needsBrace = NeedsBrace(offer);
        if (chosen.Kind == LatexSuggestionKind.Command && CharAt(end) is '{' or '[')
        {
            code = chosen.Name; // Ya tiene sus argumentos: solo cambia la orden.
        }
        else if (chosen.Kind == LatexSuggestionKind.Environment && code != chosen.Name)
        {
            end += CharAt(end) == '}' ? 1 : 0; // El entorno entero trae la suya.
        }
        else if (needsBrace)
        {
            code += "}";
        }

        CloseSuggestions();
        Write(offer.Start, end - offer.Start, code);

        // Dentro de \ref{}, \cite{} o \begin{} se sigue ofreciendo.
        if (chosen.Kind == LatexSuggestionKind.Command && CharAt(_editor.CaretOffset - 1) == '{')
        {
            OfferSuggestions(asked: false);
        }
    }

    /// <summary>
    /// Escribe una plantilla como un solo paso: cada renglón con la sangría del primero, el cursor en <c>|</c> y las llaves vacías
    /// que siguen, a la espera de Tab.
    /// </summary>
    private void Write(int start, int length, string template)
    {
        var document = _editor.Document;
        var line = document.GetLineByOffset(start);
        var written = document.GetText(line.Offset, start - line.Offset);
        var indent = written[..(written.Length - written.TrimStart().Length)];
        var newLine = line.DelimiterLength == 2 || (line.PreviousLine?.DelimiterLength ?? 0) == 2 ? "\r\n" : "\n";
        var text = template.Replace("\n", newLine + indent, StringComparison.Ordinal);
        var mark = text.IndexOf('|', StringComparison.Ordinal);
        text = mark < 0 ? text : text.Remove(mark, 1);
        _completing = true;
        try
        {
            document.Replace(start, length, text);
            _editor.CaretOffset = start + (mark < 0 ? text.Length : mark);
            _editor.SelectionLength = 0;
        }
        finally
        {
            _completing = false;
        }

        // Los huecos de antes siguen valiendo solo si se está dentro de uno: \frac{\sqrt{}}{}.
        var caret = _editor.CaretOffset;
        _holes.RemoveAll(h => h.IsDeleted || h.Offset < caret);
        if (mark >= 0)
        {
            for (var i = mark; i < text.Length; i++)
            {
                if (text[i] is '}' or ']' && (i == mark || text[i - 1] is '{' or '['))
                {
                    var anchor = document.CreateAnchor(start + i);
                    anchor.MovementType = AnchorMovementType.AfterInsertion;
                    _holes.Add(anchor);
                }
            }
        }

        _holes.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        Reveal(caret);
    }

    /// <summary>Adónde lleva Tab: al hueco siguiente o, si no quedan, fuera de la llave. Solo cerca de donde se está escribiendo.</summary>
    private int? NextHole()
    {
        _holes.RemoveAll(h => h.IsDeleted);
        var caret = _editor.CaretOffset;
        var here = _holes.FindIndex(h => h.Offset >= caret);
        if (here < 0 || _editor.Document.GetLineByOffset(caret) != _editor.Document.GetLineByOffset(_holes[here].Offset) && CharAt(caret - 1) is '\n' or '\0')
        {
            _holes.Clear();
            return null;
        }

        var hole = _holes[here];
        if (hole.Offset > caret && _editor.Document.GetText(caret, hole.Offset - caret).AsSpan().ContainsAny("{\n"))
        {
            _holes.RemoveRange(0, here);
            return hole.Offset;
        }

        _holes.RemoveRange(0, here + 1);
        return _holes.Count > 0 ? _holes[0].Offset : hole.Offset + 1;
    }

    private static Grid Row(LatexSuggestion suggestion)
    {
        var glyph = new TextBlock
        {
            Classes = { "icon" },
            FontSize = 17,
            Width = 20,
            VerticalAlignment = VerticalAlignment.Center,
            Text = suggestion.Kind switch
            {
                LatexSuggestionKind.Command => "\ue86f",
                LatexSuggestionKind.Environment => "\ue574",
                LatexSuggestionKind.Label => "\ue892",
                LatexSuggestionKind.Citation => "\ue865",
                LatexSuggestionKind.File => "\ue24d",
                _ => "\ue1a1",
            },
        };
        glyph[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("SubBrush");
        var name = new TextBlock { Text = suggestion.Kind == LatexSuggestionKind.Command ? "\\" + suggestion.Name : suggestion.Name, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230 };
        name[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("Code");
        var detail = new TextBlock
        {
            Classes = { "detail" },
            FontSize = 12,
            Text = suggestion.Package is { } package ? $"{suggestion.Detail ?? "Falta"} · pide {package}" : suggestion.Detail,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(detail, 2);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), ColumnSpacing = 9, Children = { glyph, name, detail } };
    }
}
