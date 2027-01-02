using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Headless;
using TeXSync.Conversion;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Fidelity;

/// <summary>
/// La matriz de conversión: pasa cada documento a cada formato, vuelve a leer el resultado y cuenta qué no llegó
/// (<see cref="DocumentContents"/>). Un archivo de Office se valida además con el SDK oficial.
/// </summary>
internal static class ConversionCheck
{
    private sealed record Row(string Name, FileFormat From, FileFormat To, string? Failure, IReadOnlyList<ContentLoss> Losses, int SchemaErrors, int Words, TimeSpan Time);

    private static readonly ConversionDefaults Defaults = new(PageSetup.ForRegion("ES"), "es-ES");

    public static FileFormat? FormatOf(string path) => Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".DOCX" or ".DOCM" or ".DOTX" => FileFormat.Word,
        ".PPTX" or ".PPTM" or ".POTX" => FileFormat.PowerPoint,
        ".TEX" => FileFormat.Latex,
        ".PDF" => FileFormat.Pdf,
        ".MD" or ".MARKDOWN" => FileFormat.Markdown,
        ".HTML" or ".HTM" => FileFormat.Html,
        ".RTF" => FileFormat.Rtf,
        _ => null,
    };

    /// <param name="targets">Formatos de destino; vacío, todos.</param>
    /// <returns>El informe y si no hubo fallos ni errores de esquema.</returns>
    public static async Task<(string Report, bool Passed)> RunAsync(IReadOnlyList<string> files, IReadOnlyCollection<FileFormat> targets, string? output)
    {
        AppBuilder.Configure<Application>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).WithEmojiFont().SetupWithoutStarting();
        if (output is not null)
        {
            Directory.CreateDirectory(output);
        }

        var rows = new List<Row>();
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var from = FormatOf(file)!.Value;
            Document document;
            try
            {
                document = Converter.Load(file, from);
            }
            catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or IOException)
            {
                continue; // Dañado o cifrado: lo cuenta la comprobación de fidelidad.
            }

            foreach (var to in Enum.GetValues<FileFormat>().Where(t => (t != from || t == FileFormat.Latex) && (targets.Count == 0 || targets.Contains(t))))
            {
                rows.Add(await ConvertAsync(name, document, from, to, output));
            }
        }

        return (Report(rows), rows.TrueForAll(r => r.Failure is null && r.SchemaErrors == 0));
    }

    private static async Task<Row> ConvertAsync(string name, Document document, FileFormat from, FileFormat to, string? output)
    {
        var watch = Stopwatch.StartNew();
        var before = DocumentContents.Of(document);
        try
        {
            byte[] content;
            IReadOnlyList<ContentLoss> losses;
            if (to == FileFormat.Pdf)
            {
                using var pdf = new MemoryStream();
                await PdfExport.WriteAsync(document, pdf, name);
                content = pdf.ToArray();
                losses = before.MissingFrom(DocumentContents.Of(Converter.Load(content, to)));
            }
            else
            {
                // Lo que vino de LaTeX se escribe como documento nuevo, no copiando su código.
                var result = Converter.Convert(from == to ? document with { Source = null } : document, to, Defaults);
                (content, losses) = (result.Content, result.Losses);
            }

            var time = watch.Elapsed;
            if (output is not null)
            {
                File.WriteAllBytes(Path.Combine(output, name + to switch { FileFormat.Word => ".docx", FileFormat.PowerPoint => ".pptx", FileFormat.Latex => ".tex", FileFormat.Markdown => ".md", FileFormat.Html => ".html", FileFormat.Rtf => ".rtf", FileFormat.Text => ".txt", _ => ".pdf" }), content);
            }

            return new Row(name, from, to, null, losses, to is FileFormat.Word or FileFormat.PowerPoint ? FidelityCheck.SchemaErrors(content) : 0, before[ContentKind.Words], time);
        }
        catch (Exception exception) // Una conversión que falla es un resultado: se cuenta y se sigue con las demás.
        {
            var place = exception.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("TeXSync.", StringComparison.Ordinal))?.Trim();
            return new Row(name, from, to, $"{exception.GetType().Name}: {exception.Message} {place}", [], 0, before[ContentKind.Words], watch.Elapsed);
        }
    }

    private static string Report(List<Row> rows)
    {
        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder("| Documento | De | A | Tiempo | Errores de esquema | Falta |\n|---|---|---|---:|---:|---|\n");
        foreach (var r in rows)
        {
            var missing = r.Failure is { } failure ? "❌ " + failure.Replace('|', '/')
                : r.Losses.Count == 0 ? "✅" : string.Join("; ", r.Losses.Select(l => l.Text + (l.Example is null ? string.Empty : $" ({l.Example})")));
            text.AppendLine(c, $"| {r.Name} | {r.From} | {r.To} | {r.Time.TotalMilliseconds:F0} ms | {r.SchemaErrors} | {missing} |");
        }

        text.AppendLine().AppendLine("| De | A | Conversiones | Fallos | Completas | Con errores de esquema | Palabras conservadas | Otras pérdidas |").AppendLine("|---|---|---:|---:|---:|---:|---:|---|");
        foreach (var pair in rows.GroupBy(r => (r.From, r.To)).OrderBy(g => g.Key))
        {
            var done = pair.Where(r => r.Failure is null).ToList();
            var lost = done.SelectMany(r => r.Losses).ToLookup(l => l.Kind);
            var words = done.Sum(r => (long)r.Words);
            var others = string.Join(", ", lost.Where(k => k.Key != ContentKind.Words).OrderBy(k => k.Key).Select(k => $"{k.Sum(l => l.Count)} {k.Key}"));
            text.AppendLine(c, $"| {pair.Key.From} | {pair.Key.To} | {pair.Count()} | {pair.Count() - done.Count} | {done.Count(r => r.Losses.Count == 0)} | {done.Count(r => r.SchemaErrors > 0)} | {(words == 0 ? 1 : 1 - (lost[ContentKind.Words].Sum(l => l.Count) / (double)words)):P2} | {others} |");
        }

        return text.ToString();
    }
}
