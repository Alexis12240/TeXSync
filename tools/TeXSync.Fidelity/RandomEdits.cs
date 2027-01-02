using System.Globalization;
using System.Text;
using TeXSync.Conversion;
using TeXSync.Model;

namespace TeXSync.Fidelity;

/// <summary>
/// Ediciones al azar sobre documentos reales: unir, partir, borrar, pegar y dar formato entre sitios cualesquiera, guardar y
/// volver a abrir. Encuentra lo que no aparece editando siempre lo mismo. Con la misma semilla hace lo mismo.
/// </summary>
internal static class RandomEdits
{
    private const int Steps = 12;

    public static (string Report, bool Passed) Run(IReadOnlyList<string> files, int seeds)
    {
        var text = new StringBuilder();
        var (runs, failed) = (0, 0);
        foreach (var file in files)
        {
            var format = ConversionCheck.FormatOf(file)!.Value;
            var package = File.ReadAllBytes(file);
            Document document;
            try
            {
                document = Converter.Load(package, format);
            }
            catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException)
            {
                continue;
            }

            if (document.AllParagraphs().Take(2).Count() < 2)
            {
                continue;
            }

            var errors = FidelityCheck.SchemaErrors(package);
            for (var seed = 1; seed <= seeds; seed++)
            {
                runs++;
                if (RunOne(document, format, seed, errors) is { } error)
                {
                    failed++;
                    text.AppendLine(CultureInfo.InvariantCulture, $"❌ {Path.GetFileName(file)}, semilla {seed}: {error}");
                }
            }
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"{runs - failed} de {runs} sesiones sin errores.");
        return (text.ToString(), failed == 0);
    }

    private static string? RunOne(Document document, FileFormat format, int seed, int originalErrors)
    {
#pragma warning disable CA5394 // No es para seguridad: se quiere repetir.
        var random = new Random(seed);
        var step = "editar";
        var done = new List<string>();
        try
        {
            for (var i = 0; i < Steps; i++)
            {
                var (name, edit) = Edits[random.Next(Edits.Length)];
                var (a, b) = (Somewhere(document, random), random.Next(3) == 0 ? Somewhere(document, random) : default);
                var near = b == default ? Near(document, a, random) : b;
                near = Container(near) == Container(a) ? near : a; // Quien edita no selecciona entre dos celdas: borra celdas.
                step = name;
                done.Add(name);
                document = a <= near ? edit(document, a, near) : edit(document, near, a);
                document = document.Settle(null).Document; // Como hace el editor: en una diapositiva todo va en un objeto.
            }

            step = "guardar";
            var saved = Save(document, format);
            if (Environment.GetEnvironmentVariable("TEXSYNC_GUARDAR") is { } copy)
            {
                File.WriteAllBytes(copy, saved);
            }

            step = "reabrir";
            var reopened = Converter.Load(saved, format);
            step = "comparar";
            var (before, after) = (Text(document), Text(reopened));
            if (before != after)
            {
                var at = before.Zip(after).TakeWhile(p => p.First == p.Second).Count();
                return $"el texto cambia: «{Around(before, at)}» → «{Around(after, at)}» tras {string.Join(", ", done)}";
            }

            var errors = FidelityCheck.SchemaErrors(saved);
            return errors > originalErrors ? $"{originalErrors} → {errors} errores de esquema ({FidelityCheck.FirstSchemaError(saved)}) tras {string.Join(", ", done)}" : null;
        }
        catch (Exception exception) // Cualquier excepción es un fallo: se anota y se sigue.
        {
            var place = exception.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("TeXSync.", StringComparison.Ordinal))?.Trim();
            return $"al {step}: {exception.GetType().Name}: {exception.Message} {place} tras {string.Join(", ", done)}";
        }

        static string Around(string text, int at) => text[Math.Max(0, at - 20)..Math.Min(text.Length, at + 40)].ReplaceLineEndings("¶");
    }

    private static readonly (string Name, Func<Document, TextPosition, TextPosition, Document> Edit)[] Edits =
    [
        ("borrar", (d, a, b) => d.Delete(a, b).Document),
        ("sustituir", (d, a, b) => { var (next, at) = d.Delete(a, b); return next.InsertText(at, "nuevo & <texto>").Document; }),
        ("partir", (d, a, _) => d.SplitParagraph(a).Document),
        ("unir", (d, a, _) => d.Backspace(a with { Offset = 0 }).Document),
        ("suprimir", (d, a, _) => d.DeleteForward(a).Document),
        ("escribir", (d, a, _) => d.InsertText(a, "escrito \"aquí\" ").Document),
        ("negrita", (d, a, b) => d.ToggleFormat(a, b, FormatToggle.Bold)),
        ("color", (d, a, b) => d.SetColor(a, b, "C00000")),
        ("alinear", (d, a, b) => d.SetAlignment(a, b, ParagraphAlignment.Center)),
        ("lista", (d, a, b) => d.ToggleList(a, b, numbered: true)),
        ("pegar", (d, a, b) => d.Paste(b, d.Copy(a, b)).Document),
    ];

    /// <summary>Donde se puede poner el cursor: en una diapositiva, solo dentro de sus objetos.</summary>
    private static List<BlockPath> Writable(Document document)
    {
        var placed = document.ArePlaced();
        return [.. document.AllParagraphs().Where(p => !placed || p.Steps.Length > 1)];
    }

    private static string Container(TextPosition position) => string.Join('/', position.Paragraph.Steps.SkipLast(1));

    private static TextPosition Somewhere(Document document, Random random)
    {
        var paragraphs = Writable(document);
        var path = paragraphs[random.Next(paragraphs.Count)];
        return new TextPosition(path, random.Next(document.ParagraphAt(path).PlainText.Length + 1));
    }

    private static TextPosition Near(Document document, TextPosition from, Random random)
    {
        var paragraphs = Writable(document);
        var path = paragraphs[Math.Min(paragraphs.IndexOf(from.Paragraph) + random.Next(3), paragraphs.Count - 1)];
        return new TextPosition(path, random.Next(document.ParagraphAt(path).PlainText.Length + 1));
    }
#pragma warning restore CA5394

    private static byte[] Save(Document document, FileFormat format)
    {
        using var output = new MemoryStream();
        if (format == FileFormat.PowerPoint)
        {
            TeXSync.Formats.Pptx.PptxFile.Save(document, output);
        }
        else
        {
            TeXSync.Formats.Docx.DocxFile.Save(document, output);
        }

        return output.ToArray();
    }

    private static string Text(Document document) => string.Join('\n', document.AllParagraphs().Select(p => document.ParagraphAt(p).PlainText));
}
