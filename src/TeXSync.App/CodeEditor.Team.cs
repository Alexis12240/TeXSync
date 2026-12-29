using Avalonia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using TeXSync.Collaboration;

namespace TeXSync.App;

/// <summary>El código cuando lo editan varias personas: lo que se escribe aquí va a la copia común, y lo que llega de ella se pone aquí.</summary>
internal sealed partial class CodeEditor
{
    /// <summary>Lo tecleado seguido, sin pararse más de esto, se deshace junto.</summary>
    private const int Pause = 800;

    private Team? _shared;

    /// <summary>El último texto que dice lo mismo que las páginas, y en qué momento lo era.</summary>
    private (string Text, ITextSourceVersion Version)? _agreed;

    /// <summary>Lo que cambia ya está en la copia común.</summary>
    private bool _receiving;

    /// <summary>Hasta dónde llegó lo último que se tecleó y cuándo, y si en este cambio ya hubo otro.</summary>
    private (int Offset, long Time, bool Started) _typed;

    /// <summary>Empieza a compartir lo que se escribe, o deja de hacerlo con <c>null</c>. El historial pasa a ser el de quien usa este equipo.</summary>
    public void Share(Team? team)
    {
        var document = _editor.Document;
        document.Changed -= Tell;
        document.UpdateStarted -= StartChange;
        _shared = team;
        document.UndoStack.SizeLimit = team is null ? int.MaxValue : 0;
        document.UndoStack.ClearAll();
        if (team is not null)
        {
            Receive([], () => Show(team.Text.ToString()));
            document.Changed += Tell;
            document.UpdateStarted += StartChange;
        }
    }

    /// <summary>Pone lo que escribió otra persona sin mover el cursor de su texto ni lo que se está leyendo.</summary>
    public void Receive(IReadOnlyList<Splice> changes)
    {
        if (_shared is not { } team)
        {
            return;
        }

        var view = _editor.TextArea.TextView;
        var document = _editor.Document;
        var first = document.CreateAnchor(TopOffset);
        first.SurviveDeletion = true;
        var above = view.GetVisualTopByDocumentLine(first.Line) - view.ScrollOffset.Y;

        // Lo que alguien pone justo donde está el cursor queda detrás de él.
        var caret = document.CreateAnchor(Caret);
        caret.MovementType = AnchorMovementType.BeforeInsertion;
        caret.SurviveDeletion = true;
        var chosen = _editor.SelectionLength > 0;
        Receive(changes, () =>
        {
            using (document.RunUpdate())
            {
                foreach (var change in changes)
                {
                    document.Replace(change.Offset, change.Removed, change.Inserted);
                    if (change.Offset < _typed.Offset)
                    {
                        _typed.Offset += change.Inserted.Length - change.Removed; // Lo que se estaba tecleando sigue siendo una sola cosa.
                    }
                }
            }

            if (!chosen && Caret != caret.Offset)
            {
                _editor.CaretOffset = caret.Offset;
            }
        });

        // La copia manda: si algo no cuadrara, se pone igual.
        if (document.TextLength != team.Text.Length)
        {
            Receive([], () => Show(team.Text.ToString()));
        }

        if (Scroller is { } scroll && Math.Abs(view.GetVisualTopByDocumentLine(first.Line) - view.ScrollOffset.Y - above) is > 0.5 and var _)
        {
            scroll.Offset = new Vector(0, Math.Max(0, view.GetVisualTopByDocumentLine(first.Line) - above));
        }
    }

    /// <summary>El texto de ahora dice lo mismo que las páginas, que lo escribirían así.</summary>
    public void Agree(string text) => _agreed = _shared is null ? null : (text, _editor.Document.Version);

    /// <summary>Dónde está ahora lo que estaba ahí cuando el código y las páginas decían lo mismo.</summary>
    public int Since(int offset) => _agreed is { } agreed && offset <= agreed.Text.Length ? agreed.Version.MoveOffsetTo(_editor.Document.Version, offset) : offset;

    /// <summary>
    /// Escribe lo que cambió en las páginas aunque, mientras tanto, otra persona haya cambiado el código: solo el trozo distinto, donde
    /// quedó ahora.
    /// </summary>
    public void Merge(string text)
    {
        if (_agreed is not { } agreed || agreed.Text == text)
        {
            return;
        }

        var (start, removed, inserted) = Different(agreed.Text, text);
        var now = _editor.Document.Version;
        var from = agreed.Version.MoveOffsetTo(now, start, AnchorMovementType.BeforeInsertion);
        var to = removed == 0 ? from : Math.Max(from, agreed.Version.MoveOffsetTo(now, start + removed, AnchorMovementType.BeforeInsertion));
        _setting = true;
        try
        {
            _editor.Document.Replace(from, to - from, inserted);
        }
        finally
        {
            _setting = false;
        }
    }

    /// <summary>
    /// El mismo código sin el espacio que se acaba de poner al final de una línea. Al leerlo de vuelta LaTeX no lo cuenta, así que cada
    /// palabra escrita en las páginas dejaría uno de más.
    /// </summary>
    public string WithoutLastSpace(string text)
    {
        if (_agreed is not { } agreed)
        {
            return text;
        }

        var (start, removed, inserted) = Different(agreed.Text, text);
        var end = start + inserted.Length;
        return inserted.EndsWith(' ') && (end == text.Length || text[end] is '\r' or '\n') ? agreed.Text.Remove(start, removed).Insert(start, inserted.TrimEnd(' ')) : text;
    }

    /// <summary>La letra más cercana a un punto de este control y a cuántas letras y líneas de ella queda; <c>null</c> fuera del código.</summary>
    public (int Offset, Vector Away)? SpotAt(Point point)
    {
        var view = _editor.TextArea.TextView;
        if (this.TranslatePoint(point, view) is not { } inside || !new Rect(view.Bounds.Size).Contains(inside) || !view.VisualLinesValid)
        {
            return null;
        }

        var at = inside + view.ScrollOffset;
        var place = view.GetPositionFloor(at) is { } found ? found : new TextViewPosition(_editor.Document.GetLocation(_editor.Document.TextLength));
        var letter = view.GetVisualPosition(place, VisualYPosition.LineTop);
        return (_editor.Document.GetOffset(place.Location), new Vector((at.X - letter.X) / view.WideSpaceWidth, (at.Y - letter.Y) / view.DefaultLineHeight));
    }

    /// <summary>Dónde se ve en este control una letra, o un punto a esa distancia de ella, aunque ahora quede fuera de lo que se alcanza a ver.</summary>
    public Point? PointOf(int offset, Vector away = default)
    {
        var view = _editor.TextArea.TextView;
        if (offset < 0 || offset > _editor.Document.TextLength || !view.VisualLinesValid)
        {
            return null;
        }

        var letter = view.GetVisualPosition(new TextViewPosition(_editor.Document.GetLocation(offset)), VisualYPosition.LineTop) - view.ScrollOffset;
        return view.TranslatePoint(letter + new Point(away.X * view.WideSpaceWidth, away.Y * view.DefaultLineHeight), this);
    }

    /// <summary>Los recuadros de un trozo elegido, de lo que se ve.</summary>
    public IEnumerable<Rect> RectanglesOf(int start, int end)
    {
        var view = _editor.TextArea.TextView;
        if (start >= end || end > _editor.Document.TextLength || view is not { VisualLinesValid: true, VisualLines.Count: > 0 } || view.TranslatePoint(default, this) is not { } origin)
        {
            return [];
        }

        return BackgroundGeometryBuilder.GetRectsForSegment(view, new TextSegment { StartOffset = start, EndOffset = end }).Select(r => r.Translate(origin));
    }

    /// <summary>El alto de una línea y el sitio donde se ve el texto, sin los números.</summary>
    public (double Line, Rect Area) TextPlace => (_editor.TextArea.TextView.DefaultLineHeight, _editor.TextArea.TextView is var view && view.TranslatePoint(default, this) is { } origin ? new Rect(origin, view.Bounds.Size) : default);

    /// <summary>Dónde empezó a elegirse; el cursor si no hay nada elegido.</summary>
    public int Anchor => _editor.SelectionLength == 0 ? Caret : Caret == _editor.SelectionStart ? _editor.SelectionStart + _editor.SelectionLength : _editor.SelectionStart;

    /// <summary>El único trozo distinto entre dos textos.</summary>
    private static (int Start, int Removed, string Inserted) Different(string old, string text)
    {
        var start = old.AsSpan().CommonPrefixLength(text);
        var limit = Math.Min(old.Length, text.Length) - start;
        var tail = 0;
        while (tail < limit && old[^(tail + 1)] == text[^(tail + 1)])
        {
            tail++;
        }

        return (start, old.Length - start - tail, text[start..^tail]);
    }

    /// <summary>
    /// Cambia el texto por otro tocando solo lo distinto, línea por línea si son las mismas: cambiarlo entero borraría lo que otra
    /// persona está escribiendo, y movería su cursor.
    /// </summary>
    private void ReplaceDifferent(string text)
    {
        var document = _editor.Document;
        var lines = text.Split('\n');
        using (document.RunUpdate())
        {
            if (lines.Length != document.LineCount)
            {
                var (start, removed, inserted) = Different(document.Text, text);
                document.Replace(start, removed, inserted);
                return;
            }

            for (var i = 1; i <= lines.Length; i++)
            {
                var line = document.GetLineByNumber(i);
                var (start, removed, inserted) = Different(document.GetText(line), lines[i - 1].TrimEnd('\r'));
                if (removed > 0 || inserted.Length > 0)
                {
                    document.Replace(line.Offset + start, removed, inserted);
                }
            }
        }
    }

    private void Receive(IReadOnlyList<Splice> changes, Action apply)
    {
        (_receiving, _setting) = (true, true);
        try
        {
            apply();
        }
        finally
        {
            (_receiving, _setting) = (false, false);
        }
    }

    private void StartChange(object? sender, EventArgs e) => _typed.Started = false;

    private void Tell(object? sender, DocumentChangeEventArgs e)
    {
        if (_receiving || _shared is not { } team)
        {
            return;
        }

        var inserted = e.InsertedText.Text;
        var now = Environment.TickCount64;
        var follows = now - _typed.Time < Pause && (e.RemovalLength == 0 ? e.Offset == _typed.Offset && inserted.Length < 3 && !inserted.Contains('\n', StringComparison.Ordinal)
            : inserted.Length == 0 && e.RemovalLength < 3 && e.Offset + e.RemovalLength == _typed.Offset);
        team.Edit(new Splice(e.Offset, e.RemovalLength, inserted), joined: _typed.Started || follows);
        _typed = (e.Offset + inserted.Length, now, true);
    }

    /// <summary>Deshace o rehace: con otras personas, solo lo de quien usa este equipo.</summary>
    private void Replay(Func<IReadOnlyList<Splice>>? shared, Func<bool> own)
    {
        if (shared is null)
        {
            own();
            return;
        }

        var changes = shared();
        if (changes.Count == 0)
        {
            return;
        }

        Receive(changes);
        _typed = default;
        var last = changes[^1];
        _editor.CaretOffset = Math.Min(last.Offset + last.Inserted.Length, _editor.Document.TextLength);
        Dispatcher.UIThread.Post(() => _editor.TextArea.Caret.BringCaretToView(), DispatcherPriority.Loaded);
        Written?.Invoke(this, EventArgs.Empty);
    }
}
