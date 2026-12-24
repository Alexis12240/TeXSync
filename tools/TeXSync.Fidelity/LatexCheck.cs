using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Headless;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Rendering;

namespace TeXSync.Fidelity;

/// <summary>
/// Exporta cada <c>.docx</c> a LaTeX y, si se indica un motor (<c>lualatex</c>, <c>xelatex</c>, <c>pdflatex</c>), lo
/// compila. Mide lo que importa de la exportación: que el <c>.tex</c> compile y cuántos avisos deja.
/// </summary>
internal static class LatexCheck
{
    private static readonly LatexPainter Painter = new(Pictures.ToPng, Pictures.Draw);

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    public static string Run(IReadOnlyList<string> files, string output, string? engine)
    {
        AppBuilder.Configure<Application>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        Directory.CreateDirectory(output);
        var results = new ConcurrentBag<(string Name, int Warnings, string? Error, bool Compiled)>();
        var exported = new List<(string Name, string Folder, int Warnings)>();
        foreach (var file in files) // Avalonia dibuja en un solo hilo; lo lento, compilar, va en paralelo.
        {
            var name = Path.GetFileNameWithoutExtension(file);
            try
            {
                var document = DocxFile.Load(file);
                var folder = Path.Combine(output, name);
                Directory.CreateDirectory(folder);
                exported.Add((name, folder, LatexFile.Save(document, Path.Combine(folder, name + ".tex"), Painter).Length));
            }
            catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or NotSupportedException or InvalidOperationException)
            {
                results.Add((name, 0, "no se abre: " + exception.GetType().Name, false));
            }
        }

        Parallel.ForEach(exported, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, document =>
        {
            var error = engine is null ? null : Compile(engine, document.Folder, document.Name);
            results.Add((document.Name, document.Warnings, error, engine is not null && error is null));
        });

        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder("| Documento | Avisos | Resultado |\n|---|---:|---|\n");
        foreach (var r in results.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            text.AppendLine(c, $"| {r.Name} | {r.Warnings} | {(r.Error is null ? engine is null ? "exportado" : "✅ compila" : "❌ " + r.Error.Replace('|', '/'))} |");
        }

        var opened = results.Count(r => r.Error is null || !r.Error.StartsWith("no se abre", StringComparison.Ordinal));
        var summary = engine is null
            ? string.Create(c, $"{opened} documentos exportados.")
            : string.Create(c, $"{results.Count(r => r.Compiled)} de {opened} documentos exportados compilan con {engine}.");
        text.AppendLine().AppendLine(summary);
        foreach (var group in results.Where(r => r.Error is not null && !r.Error.StartsWith("no se abre", StringComparison.Ordinal)).GroupBy(r => r.Error).OrderByDescending(g => g.Count()))
        {
            text.AppendLine(c, $"- {group.Count()} × {group.Key}");
        }

        return text.ToString();
    }

    /// <summary>Compila en la carpeta del documento; devuelve el primer error de LaTeX o <c>null</c> si compila.</summary>
    internal static string? Compile(string engine, string folder, string name)
    {
        var start = new ProcessStartInfo(engine, ["-interaction=nonstopmode", "-halt-on-error", name + ".tex"])
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(start)!;
        _ = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(Timeout))
        {
            process.Kill(entireProcessTree: true);
            return "tiempo agotado";
        }

        if (process.ExitCode == 0) // Sin PDF si el documento no tiene contenido («No pages of output»).
        {
            return null;
        }

        var log = Path.Combine(folder, name + ".log");
        var line = File.Exists(log) ? File.ReadLines(log, Encoding.Latin1).FirstOrDefault(l => l.StartsWith('!')) : null;
        return line?.Trim() ?? $"código de salida {process.ExitCode}";
    }
}
