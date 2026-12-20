using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Fidelity;

/// <summary>
/// Abre cada <c>.tex</c> y comprueba lo que promete el lector: que al rearmarlo salga idéntico, que corregir un texto
/// cambie solo esas letras, y que tras borrar, partir o poner en negrita un párrafo el archivo diga lo mismo que el modelo.
/// </summary>
internal static class LatexReadCheck
{
    private const string Mark = "Xyz";

    /// <summary>Párrafos que se editan por documento, repartidos por todo él.</summary>
    private const int Samples = 60;

    /// <summary>Carpeta del archivo que se comprueba, donde están sus imágenes.</summary>
    private static string? _directory;

    /// <summary>Su nombre sin extensión, el de su bibliografía compuesta.</summary>
    private static string? _name;

    /// <summary>Copias editadas que compilan.</summary>
    private static int _compiled;

    /// <param name="engine">Motor de LaTeX con el que compilar cada archivo con muchas ediciones a la vez, o <c>null</c>.</param>
    public static string Run(IReadOnlyList<string> files, string? engine)
    {
        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder("| Documento | Bloques | Texto editable | Abrir | Idéntico | Corregir | Borrar | Partir | Negrita |\n|---|---:|---:|---:|---|---|---|---|---|\n");
        var (identical, clean, editable) = (0, 0, 0d);
        var kinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var all = new StringBuilder();
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            var clock = Stopwatch.StartNew();
            var document = LatexFile.Load(file);
            clock.Stop();
            _directory = Path.GetDirectoryName(Path.GetFullPath(file));
            _name = Path.GetFileNameWithoutExtension(file);
            var original = LatexFile.Export(document).Tex;
            var failures = new List<string>();

            // Con otra matriz de bloques, los mismos nodos obligan a rearmar el archivo en vez de devolverlo.
            var rebuilt = LatexFile.Export(document with { Blocks = [.. document.Blocks] });
            var same = rebuilt.Tex;
            var isIdentical = same == original && !rebuilt.ChangedParts.Any() && (bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(rebuilt.Main)) || bytes.AsSpan().SequenceEqual(Encoding.Latin1.GetBytes(rebuilt.Main))
                || bytes.AsSpan(Math.Min(3, bytes.Length)).SequenceEqual(Encoding.UTF8.GetBytes(rebuilt.Main)));
            if (!isIdentical)
            {
                var at = same.Zip(original).TakeWhile(p => p.First == p.Second).Count();
                failures.Add($"rearmar: «{Around(original, at)}» → «{Around(same, at)}»");
            }

            var paragraphs = Enumerable.Range(0, document.Blocks.Length).Where(i => document.Blocks[i] is Paragraph { Field: null } p && p.Inlines.Any(IsWord)).ToList();
            var sampled = paragraphs.Where((_, i) => i % Math.Max(1, paragraphs.Count / Samples) == 0).ToList();
            var corrected = Try("corregir", sampled, failures, document, i => Correct(document, i, original));
            var deleted = Try("borrar", sampled, failures, document, i => Reread(document, document with { Blocks = document.Blocks.RemoveAt(i) }));
            var split = Try("partir", sampled.FindAll(i => document.Blocks[i] is Paragraph { StyleId: not ("Title" or "Subtitle") }), failures, document, i => Reread(document, Split(document, i)));
            var bold = Try("negrita", sampled, failures, document, i => Reread(document, Embolden(document, i)));

            if (engine is not null && CompileEdited(document, sampled, file, engine) is { } error)
            {
                failures.Add("compilar: " + error);
            }

            foreach (var failure in failures.Take(12))
            {
                all.AppendLine(c, $"- {Path.GetFileNameWithoutExtension(file)}: {failure.Replace("\n", "⏎", StringComparison.Ordinal)}");
            }

            var (shown, preserved) = Coverage(document.Blocks, kinds);
            var share = shown + preserved == 0 ? 1 : shown / (double)(shown + preserved);
            editable += share;
            identical += isIdentical ? 1 : 0;
            clean += failures.Count == 0 ? 1 : 0;
            text.AppendLine(c, $"| {Path.GetFileNameWithoutExtension(file)} ({bytes.Length / 1024} KB) | {document.Blocks.Length} | {share:P0} | {clock.ElapsedMilliseconds} ms | {(isIdentical ? "✅" : "❌")} | {corrected} | {deleted} | {split} | {bold} |");
        }

        text.AppendLine().Append(all).AppendLine(c, $"{identical} de {files.Count} archivos se rearman idénticos; {clean} pasan todas las ediciones. Texto editable medio: {editable / Math.Max(1, files.Count):P1}.{(engine is null ? string.Empty : $" Compilan {_compiled} copias editadas.")}");
        text.AppendLine("Conservado sin editar: " + string.Join(", ", kinds.OrderByDescending(k => k.Value).Take(40).Select(k => $"{k.Key} ×{k.Value}")));
        return text.ToString();
    }

    /// <summary>Corrige, parte y pone en negrita párrafos alternos y compila el resultado; si el original no compila, no cuenta.</summary>
    private static string? CompileEdited(Document document, List<int> samples, string file, string engine)
    {
        for (var n = samples.Count - 1; n >= 0; n--) // De atrás adelante: partir mueve los siguientes.
        {
            document = (n % 4) switch
            {
                0 => Split(document, samples[n]),
                1 => Embolden(document, samples[n]),
                2 => document with { Blocks = document.Blocks.RemoveAt(samples[n]) },
                _ => document.Blocks[samples[n]] is Paragraph p ? document.ReplaceBlock(samples[n], p with { Alignment = ParagraphAlignment.Center }) : document,
            };
        }

        var name = Path.GetFileNameWithoutExtension(file) + "-editado";
        var path = Path.Combine(_directory!, name + ".tex");
        LatexFile.Save(document, path);
        try
        {
            if (LatexCheck.Compile(engine, _directory!, name) is not { } error)
            {
                _compiled++;
                return null;
            }

            return LatexCheck.Compile(engine, _directory!, Path.GetFileNameWithoutExtension(file)) is null ? error : null;
        }
        finally
        {
            foreach (var leftover in Directory.EnumerateFiles(_directory!, name + ".*").Where(f => !f.EndsWith(".tex", StringComparison.Ordinal)).ToList())
            {
                File.Delete(leftover);
            }
        }
    }

    private static string Try(string name, List<int> samples, List<string> failures, Document document, Func<int, string?> check)
    {
        var passed = 0;
        foreach (var i in samples)
        {
            if (check(i) is { } failure)
            {
                failures.Add($"{name} párrafo {i} «{Short(document.Blocks[i].PlainText)}»: {failure}");
            }
            else
            {
                passed++;
            }
        }

        return $"{passed}/{samples.Count}";
    }

    private static bool IsWord(Inline inline) => inline is TextRun { Field: null } run && run.Text.Length > 0 && Cut(run.Text) >= 0;

    /// <summary>Una posición entre dos letras, lejos del principio.</summary>
    private static int Cut(string text)
    {
        for (var i = text.Length / 2; i < text.Length - 1; i++)
        {
            if (char.IsAsciiLetter(text[i]) && char.IsAsciiLetter(text[i + 1]))
            {
                return i + 1;
            }
        }

        return -1;
    }

    private static string? Correct(Document document, int index, string original)
    {
        var paragraph = (Paragraph)document.Blocks[index];
        var at = paragraph.Inlines.IndexOf(paragraph.Inlines.First(IsWord));
        var run = (TextRun)paragraph.Inlines[at];
        var edited = document.ReplaceBlock(index, paragraph.ReplaceInline(at, run with { Text = run.Text.Insert(Cut(run.Text), Mark) }));
        var tex = LatexFile.Export(edited).Tex;
        var prefix = tex.Zip(original).TakeWhile(p => p.First == p.Second).Count();
        if (tex.Length != original.Length + Mark.Length || !tex.AsSpan(prefix + Mark.Length).SequenceEqual(original.AsSpan(prefix)))
        {
            return $"cambia más que el texto: «{Around(original, prefix)}» → «{Around(tex, prefix)}»";
        }

        return Compare(edited, tex);
    }

    private static string? Reread(Document document, Document edited) => Compare(edited, LatexFile.Export(edited).Tex);

    /// <summary>El archivo escrito debe leerse como el modelo editado; los párrafos vacíos no existen en LaTeX.</summary>
    private static string? Compare(Document expected, string tex)
    {
        var actual = Texts(LatexFile.Load(Encoding.UTF8.GetBytes(tex), _directory, _name));
        var wanted = Texts(Fields.Update(expected).Document);
        for (var i = 0; i < Math.Max(actual.Count, wanted.Count); i++)
        {
            var (a, w) = (i < actual.Count ? actual[i] : "(nada)", i < wanted.Count ? wanted[i] : "(nada)");
            if (a != w)
            {
                var at = a.Zip(w).TakeWhile(p => p.First == p.Second).Count();
                return $"se esperaba «{Around(w, at)}» y se lee «{Around(a, at)}»";
            }
        }

        return null;
    }

    private static List<string> Texts(Document document) =>
        [.. document.Blocks.Select(b => string.Join(' ', Text(b).Split([' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries))).Where(t => t.Length > 0)];

    /// <summary>Texto de un bloque sin lo que LaTeX pone solo: citas, referencias a algo que se borró y títulos de entornos.</summary>
    private static string Text(Block block) => block is Paragraph paragraph ? string.Concat(paragraph.Inlines.Where(i => i is not PreservedInline { Kind: PreservedInline.Citation or "title" } && i.Field?.StartsWith("REF", StringComparison.Ordinal) != true).Select(i => i.PlainText)) : block.PlainText;

    private static Document Split(Document document, int index)
    {
        var paragraph = (Paragraph)document.Blocks[index];
        var at = 0;
        foreach (var inline in paragraph.Inlines)
        {
            if (IsWord(inline))
            {
                return document.SplitParagraph(new TextPosition(BlockPath.Top(index), at + Cut(inline.PlainText))).Document;
            }

            at += inline.PlainText.Length;
        }

        return document;
    }

    private static Document Embolden(Document document, int index)
    {
        var paragraph = (Paragraph)document.Blocks[index];
        var at = paragraph.Inlines.IndexOf(paragraph.Inlines.First(IsWord));
        var run = (TextRun)paragraph.Inlines[at];
        var cut = Cut(run.Text);
        var start = run.Text.LastIndexOf(' ', cut) + 1;
        var stop = run.Text.IndexOf(' ', cut) is >= 0 and var space ? space : run.Text.Length;
        ImmutableArray<Inline> pieces =
        [
            .. new[]
            {
                run with { Text = run.Text[..start] },
                run with { Text = run.Text[start..stop], Format = run.Format with { Bold = !run.Format.Bold } },
                run with { Text = run.Text[stop..] },
            }.Where(r => r.Text.Length > 0),
        ];
        return document.ReplaceBlock(index, paragraph with { Inlines = paragraph.Inlines.RemoveAt(at).InsertRange(at, pieces) });
    }

    private static (long Editable, long Preserved) Coverage(IEnumerable<Block> blocks, SortedDictionary<string, int> kinds)
    {
        var (editable, preserved) = (0L, 0L);
        void Keep(string kind, string text)
        {
            kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
            preserved += text.Length;
        }

        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph paragraph:
                    foreach (var inline in paragraph.Inlines)
                    {
                        switch (inline)
                        {
                            case PreservedInline other:
                                Keep(other.Kind, other.Text);
                                break;
                            case Equation equation:
                                editable += equation.Latex.Length;
                                break;
                            default:
                                editable += inline.PlainText.Length;
                                break;
                        }
                    }

                    break;
                case Table table:
                    var (e, p) = Coverage(table.Rows.SelectMany(r => r.Cells).SelectMany(cell => cell.Blocks), kinds);
                    (editable, preserved) = (editable + e, preserved + p);
                    break;
                case PreservedBlock other:
                    Keep(other.Kind, other.Text);
                    break;
            }
        }

        return (editable, preserved);
    }

    private static string Around(string text, int at) => text[Math.Max(0, Math.Min(at, text.Length) - 25)..Math.Min(text.Length, at + 35)];

    private static string Short(string text) => text.Length > 40 ? text[..40] + "…" : text;
}
