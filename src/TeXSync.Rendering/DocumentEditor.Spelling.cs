using System.Runtime.CompilerServices;
using System.Text;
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

    /// <summary>
    /// El idioma en que está escrito un texto, según el que dice su estilo; <c>null</c> si el texto no basta para saberlo. Sin esta función vale
    /// el del estilo.
    /// </summary>
    public Func<string, string?, string?>? LanguageOf { get; set; }

    /// <summary>Lo revisado de cada párrafo, mientras el párrafo no cambie (los párrafos son inmutables).</summary>
    private ConditionalWeakTable<Paragraph, Checked> _misspelled = new();

    /// <summary>El idioma de un documento por el que dice el estilo: es el de los títulos y otros párrafos cortos.</summary>
    private readonly Dictionary<string, string?> _spoken = new(StringComparer.Ordinal);

    private Document? _spokenIn;

    /// <param name="Declared">El idioma del estilo.</param>
    /// <param name="Own">El que se ve en el propio párrafo; <c>null</c> si es corto y vale el del documento.</param>
    private sealed record Checked(string? Declared, string? Own)
    {
        /// <summary>Con el idioma con que se buscaron: el del documento cambia al escribirlo.</summary>
        public (string? Language, List<(int Start, int Length)> Words)? Found { get; set; }
    }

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

    private (string? Language, List<(int Start, int Length)> Words) Misspellings(Paragraph paragraph)
    {
        if (_findMisspellings is not { } find)
        {
            return (null, []);
        }

        var known = _misspelled.GetValue(paragraph, p =>
        {
            var declared = Document.Styles.Resolve(p).Language;
            return new Checked(declared, LanguageOf is { } of ? of(p.PlainText, declared) : declared);
        });
        var language = known.Own ?? Spoken(known.Declared);
        if (known.Found is not { } found || found.Language != language)
        {
            var text = paragraph.PlainText;
            found = (language, [.. find(text, language).Where(w => OnlyText(paragraph, w.Start, w.Start + w.Length) && !_ignored.Contains(text.Substring(w.Start, w.Length)))]);
            known.Found = found;
        }

        return found;
    }

    /// <summary>El idioma en que empieza el documento, para los párrafos en los que no se ve; si tampoco, el que dice el estilo.</summary>
    private string? Spoken(string? declared)
    {
        if (LanguageOf is not { } of)
        {
            return declared;
        }

        if (!ReferenceEquals(_spokenIn, Document))
        {
            _spoken.Clear();
            _spokenIn = Document;
        }

        if (!_spoken.TryGetValue(declared ?? string.Empty, out var language))
        {
            var start = new StringBuilder();
            foreach (var path in Document.Paragraphs())
            {
                start.Append(Document.ParagraphAt(path).PlainText).Append('\n');
                if (start.Length > 2000)
                {
                    break;
                }
            }

            _spoken[declared ?? string.Empty] = language = of(start.ToString(), declared) ?? declared;
        }

        return language;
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

        var (language, words) = Misspellings(paragraph);
        foreach (var (start, length) in words)
        {
            if (caret.Offset >= start && caret.Offset <= start + length)
            {
                return (caret with { Offset = start }, caret with { Offset = start + length }, paragraph.PlainText.Substring(start, length), language);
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

            foreach (var (start, length) in Misspellings(paragraph).Words)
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
