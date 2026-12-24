using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Lo que cambió entre dos versiones de un documento, marcado como con el control de cambios.</summary>
public static class Comparison
{
    /// <summary>Con más combinaciones por comparar, lo distinto se da por cambiado entero.</summary>
    private const long MostWork = 4_000_000;

    /// <summary>
    /// <paramref name="after"/> con lo que se añadió marcado como insertado, y lo que se quitó de <paramref name="before"/>, en su
    /// sitio y como eliminado. Es solo para verlo: de lo quitado se enseñan el texto, las ecuaciones y las tablas. <c>null</c> si
    /// no cambió nada de eso.
    /// </summary>
    public static Document? Changes(Document before, Document after, string? author = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var insertion = new Wrapper(Wrapper.Insertion) { Author = author };
        var deletion = new Wrapper(Wrapper.Deletion) { Author = author };
        var changed = false;
        var blocks = Blocks(before.Blocks, after.Blocks);
        return changed ? after with { Blocks = blocks } : null;

        ImmutableArray<Block> Blocks(ImmutableArray<Block> old, ImmutableArray<Block> now)
        {
            var result = ImmutableArray.CreateBuilder<Block>(now.Length);
            foreach (var (removed, added) in Runs(old, now, b => b.Fingerprint, result.Add))
            {
                changed = true;

                // En cada hueco, un párrafo cambiado casi siempre está en el mismo orden: se comparan sus palabras.
                var pairs = Pairs(removed, added);
                var next = 0;
                for (var i = 0; i < added.Count; i++)
                {
                    if (pairs[i] is not { } partner)
                    {
                        result.Add(Mark(added[i], insertion));
                        continue;
                    }

                    while (next < partner)
                    {
                        AddRemoved(result, removed[next++]);
                    }

                    next = partner + 1;
                    result.Add((removed[partner], added[i]) switch
                    {
                        (Paragraph was, Paragraph @is) => @is with { Inlines = Inlines(was.Inlines, @is.Inlines) },
                        (Table was, Table @is) => Rows(was, @is),
                        _ => added[i],
                    });
                }

                while (next < removed.Count)
                {
                    AddRemoved(result, removed[next++]);
                }
            }

            return result.ToImmutable();
        }

        void AddRemoved(ImmutableArray<Block>.Builder result, Block block)
        {
            if (block is Paragraph or Table && block.PlainText.Length > 0)
            {
                result.Add(Mark(block, deletion));
            }
        }

        Table Rows(Table was, Table now) => now with
        {
            Rows = [.. now.Rows.Select((row, r) => row with
            {
                Cells = [.. row.Cells.Select((cell, c) => r < was.Rows.Length && c < was.Rows[r].Cells.Length
                    ? cell with { Blocks = Blocks(was.Rows[r].Cells[c].Blocks, cell.Blocks) }
                    : cell with { Blocks = [.. cell.Blocks.Select(b => Mark(b, insertion))] })],
            })],
        };

        ImmutableArray<Inline> Inlines(ImmutableArray<Inline> old, ImmutableArray<Inline> now)
        {
            var result = ImmutableArray.CreateBuilder<Inline>();
            foreach (var (removed, added) in Runs(Words(old), Words(now), KeyOf, result.Add))
            {
                result.AddRange(removed.Where(IsShown).Select(i => Mark(i, deletion)));
                result.AddRange(added.Select(i => Mark(i, insertion)));
            }

            return Joined(result);
        }
    }

    /// <summary>Una línea de la comparación de dos textos.</summary>
    /// <param name="Kind">1 añadida, -1 quitada, 0 igual.</param>
    /// <param name="Changed">Los tramos que cambiaron dentro de ella, si viene de otra parecida.</param>
    public sealed record Line(int Kind, string Text, ImmutableArray<(int Start, int Length)> Changed);

    /// <summary>Compara dos textos línea a línea y, en las que solo cambiaron en parte, palabra a palabra.</summary>
    public static ImmutableArray<Line> Lines(string before, string after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var result = ImmutableArray.CreateBuilder<Line>();
        foreach (var (removed, added) in Runs(Split(before), Split(after), l => new Fnv64().Add(l).Value, l => result.Add(new Line(0, l, []))))
        {
            // Si se cambiaron tantas como había, cada una viene de la suya; si no, son otras.
            var paired = removed.Count == added.Count;
            var pairs = removed.Select((old, i) => paired ? Words(old, added[i]) : ([], [])).ToList();
            result.AddRange(removed.Select((old, i) => new Line(-1, old, pairs[i].Old)));
            result.AddRange(added.Select((now, i) => new Line(1, now, paired ? pairs[i].New : [])));
        }

        return result.ToImmutable();

        static string[] Split(string text) => text.ReplaceLineEndings("\n").Split('\n');

        static (ImmutableArray<(int, int)> Old, ImmutableArray<(int, int)> New) Words(string old, string now)
        {
            List<(int, int)> gone = [], come = [];
            var (a, b) = (0, 0);
            var same = 0;
            foreach (var (removed, added) in Runs(Tokens(old), Tokens(now), w => new Fnv64().Add(w).Value, w =>
            {
                a += w.Length;
                b += w.Length;
                same += string.IsNullOrWhiteSpace(w) ? 0 : w.Length;
            }))
            {
                Take(removed, gone, ref a);
                Take(added, come, ref b);
            }

            // Sin casi nada en común, señalar palabras sueltas solo estorba.
            return same * 3 < Math.Max(old.Length, now.Length) ? ([], []) : ([.. gone], [.. come]);
        }

        static void Take(List<string> words, List<(int, int)> spans, ref int at)
        {
            var length = words.Sum(w => w.Length);
            if (length > 0)
            {
                spans.Add((at, length));
                at += length;
            }
        }
    }

    private static List<string> Tokens(string text)
    {
        List<string> tokens = [];
        for (var start = 0; start < text.Length;)
        {
            var end = start + 1;
            while (end < text.Length && char.IsLetterOrDigit(text[end]) && char.IsLetterOrDigit(text[end - 1]))
            {
                end++;
            }

            tokens.Add(text[start..end]);
            start = end;
        }

        return tokens;
    }

    /// <summary>De cada bloque añadido, el quitado del que viene: el mismo tipo, en orden y con palabras en común.</summary>
    private static int?[] Pairs(List<Block> removed, List<Block> added)
    {
        var pairs = new int?[added.Count];
        var from = 0;
        for (var i = 0; i < added.Count && from < removed.Count; i++)
        {
            for (var j = from; j < Math.Min(removed.Count, from + 20); j++)
            {
                if (Alike(removed[j], added[i]))
                {
                    pairs[i] = j;
                    from = j + 1;
                    break;
                }
            }
        }

        return pairs;
    }

    private static bool Alike(Block was, Block now)
    {
        if (was.GetType() != now.GetType())
        {
            return false;
        }

        if (was is not Paragraph || was.PlainText == now.PlainText)
        {
            return true;
        }

        var (a, b) = (WordSet(was), WordSet(now));
        return a.Count > 0 && b.Count > 0 && a.Count(b.Contains) * 3 >= Math.Min(a.Count, b.Count);

        static HashSet<string> WordSet(Block block) => new(block.PlainText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.CurrentCultureIgnoreCase);
    }

    private static bool IsShown(Inline inline) => inline is TextRun or Equation;

    /// <summary>Dos trozos son el mismo si dicen lo mismo, aunque cambie su formato: aquí se enseña qué se escribió.</summary>
    private static ulong KeyOf(Inline inline) => inline is TextRun run ? new Fnv64().Add("t").Add(run.Text).Value : inline.Fingerprint;

    private static List<Inline> Words(ImmutableArray<Inline> inlines)
    {
        List<Inline> words = [];
        foreach (var inline in inlines)
        {
            if (inline is not TextRun run)
            {
                words.Add(inline);
                continue;
            }

            words.AddRange(Tokens(run.Text).Select(t => run with { Text = t }));
        }

        return words;
    }

    /// <summary>Vuelve a unir las palabras seguidas con el mismo formato y la misma marca.</summary>
    private static ImmutableArray<Inline> Joined(ImmutableArray<Inline>.Builder words)
    {
        var result = ImmutableArray.CreateBuilder<Inline>();
        foreach (var inline in words)
        {
            if (inline is TextRun run && result.Count > 0 && result[^1] is TextRun last && last.Format == run.Format && last.Wrapper == run.Wrapper && last.Field == run.Field)
            {
                result[^1] = last with { Text = last.Text + run.Text };
            }
            else
            {
                result.Add(inline);
            }
        }

        return result.ToImmutable();
    }

    private static Block Mark(Block block, Wrapper revision) => block switch
    {
        Paragraph paragraph => paragraph with { Inlines = [.. paragraph.Inlines.Where(i => revision.Kind == Wrapper.Insertion || IsShown(i)).Select(i => Mark(i, revision))], MarkRevision = revision, Section = revision.Kind == Wrapper.Insertion ? paragraph.Section : null },
        Table table => table with { Rows = [.. table.Rows.Select(r => r with { Cells = [.. r.Cells.Select(c => c with { Blocks = [.. c.Blocks.Select(b => Mark(b, revision))] })] })] },
        _ => block,
    };

    private static Inline Mark(Inline inline, Wrapper revision) => inline with { Wrapper = revision with { Outer = inline.Wrapper } };

    /// <summary>
    /// Recorre dos listas: lo igual va a <paramref name="same"/>, tomado de la nueva, y en cada hueco se devuelve lo quitado y lo
    /// añadido.
    /// </summary>
    private static IEnumerable<(List<T> Removed, List<T> Added)> Runs<T>(IReadOnlyList<T> old, IReadOnlyList<T> now, Func<T, ulong> key, Action<T> same)
    {
        var a = old.Select(key).ToArray();
        var b = now.Select(key).ToArray();
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start])
        {
            same(now[start++]);
        }

        var (endA, endB) = (a.Length, b.Length);
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1])
        {
            endA--;
            endB--;
        }

        var (rows, columns) = (endA - start, endB - start);
        var common = (long)rows * columns <= MostWork ? new int[rows + 1, columns + 1] : null;
        if (common is not null)
        {
            for (var r = rows - 1; r >= 0; r--)
            {
                for (var c = columns - 1; c >= 0; c--)
                {
                    common[r, c] = a[start + r] == b[start + c] ? common[r + 1, c + 1] + 1 : Math.Max(common[r + 1, c], common[r, c + 1]);
                }
            }
        }

        List<T> removed = [], added = [];
        var (i, j) = (0, 0);
        while (i < rows || j < columns)
        {
            if (common is not null && i < rows && j < columns && a[start + i] == b[start + j])
            {
                if (removed.Count + added.Count > 0)
                {
                    yield return (removed, added);
                    (removed, added) = ([], []);
                }

                same(now[start + j]);
                i++;
                j++;
            }
            else if (j >= columns || (i < rows && (common is null || common[i + 1, j] >= common[i, j + 1])))
            {
                removed.Add(old[start + i++]);
            }
            else
            {
                added.Add(now[start + j++]);
            }
        }

        if (removed.Count + added.Count > 0)
        {
            yield return (removed, added);
        }

        for (var k = endB; k < b.Length; k++)
        {
            same(now[k]);
        }
    }
}
