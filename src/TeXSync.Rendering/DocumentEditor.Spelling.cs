using System.Runtime.CompilerServices;
using Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Revisión ortográfica mientras se escribe, como en Word: las palabras mal escritas se subrayan con una línea
/// ondulada y el menú contextual ofrece cambiarlas. El renderizado no conoce los diccionarios: quien crea la vista
/// da la función que encuentra las faltas de un texto en un idioma.
/// </summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Rangos de las palabras mal escritas de un texto en un idioma (<c>null</c> = el del documento).</summary>
    public Func<string, string?, IEnumerable<(int Start, int Length)>>? FindMisspellings
    {
        get => _findMisspellings;
        set
        {
            _findMisspellings = value;
            _misspelled = new();
        }
    }

    private Func<string, string?, IEnumerable<(int Start, int Length)>>? _findMisspellings;

    /// <summary>Faltas de cada párrafo, mientras el párrafo no cambie (los párrafos son inmutables).</summary>
    private ConditionalWeakTable<Paragraph, List<(int Start, int Length)>> _misspelled = new();

    /// <summary>Palabras que se pidió omitir en este documento (Omitir todo).</summary>
    private readonly HashSet<string> _ignored = new(StringComparer.Ordinal);

    /// <summary>Omitir todo: la palabra deja de marcarse en este documento.</summary>
    public void IgnoreWord(string word)
    {
        _ignored.Add(word);
        ForgetMisspellings();
    }

    /// <summary>Vuelve a revisar todo, por ejemplo tras añadir una palabra al diccionario.</summary>
    public void ForgetMisspellings()
    {
        _misspelled = new();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private List<(int Start, int Length)> Misspellings(Paragraph paragraph)
    {
        if (_findMisspellings is not { } find)
        {
            return [];
        }

        return _misspelled.GetValue(paragraph, p =>
        {
            var text = p.PlainText;
            var language = Document.Styles.Resolve(p).Language;
            return [.. find(text, language).Where(w => OnlyText(p, w.Start, w.Start + w.Length) && !_ignored.Contains(text.Substring(w.Start, w.Length)))];
        });
    }

    /// <summary>
    /// Palabra mal escrita en la que está el cursor (sin selección), para el menú contextual; <c>null</c> si no hay.
    /// </summary>
    public (TextPosition From, TextPosition To, string Word, string? Language)? MisspellingAtCaret()
    {
        if (Caret is not { } caret || HasSelection || Document.BlockAt(caret.Paragraph) is not Paragraph paragraph)
        {
            return null;
        }

        foreach (var (start, length) in Misspellings(paragraph))
        {
            if (caret.Offset >= start && caret.Offset <= start + length)
            {
                return (caret with { Offset = start }, caret with { Offset = start + length }, paragraph.PlainText.Substring(start, length), Document.Styles.Resolve(paragraph).Language);
            }
        }

        return null;
    }

    /// <summary>Cambia una palabra por otra conservando su formato, como un paso del historial.</summary>
    public void ReplaceWord(TextPosition start, TextPosition end, string replacement)
    {
        var format = Document.FormatAt(start with { Offset = start.Offset + 1 });
        var (deleted, at) = Document.Delete(start, end);
        var (inserted, after) = deleted.InsertText(at, replacement);
        Commit(null, inserted.SetFormat(at, after, format), after, null, null);
    }

    /// <summary>
    /// Rectángulos de las palabras mal escritas en una página. La palabra que se está escribiendo (con el cursor
    /// justo al final) no se marca hasta terminarla, como en Word.
    /// </summary>
    public IEnumerable<Rect> MisspelledBoxes(int page)
    {
        if (_findMisspellings is null || page >= Pages.Length)
        {
            yield break;
        }

        foreach (var line in PageLines(page))
        {
            var path = new BlockPath(line.Path);
            if (Document.BlockAt(path) is not Paragraph paragraph)
            {
                continue;
            }

            foreach (var (start, length) in Misspellings(paragraph))
            {
                if (Caret is { } caret && caret.Paragraph == path && caret.Offset == start + length && !HasSelection)
                {
                    continue;
                }

                foreach (var box in line.BoundsOf(start, start + length))
                {
                    yield return box;
                }
            }
        }
    }
}
