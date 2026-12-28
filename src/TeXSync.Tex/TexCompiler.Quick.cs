using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace TeXSync.Tex;

/// <summary>
/// La pasada rápida, para ver el PDF mientras se escribe (ADR-0043). Lo que tarda no es el texto: es arrancar, leer los paquetes
/// del preámbulo y volver a comprimir las imágenes con transparencia. Todo eso se deja hecho una vez, y un LaTeX espera ya
/// abierto con el preámbulo leído. Solo con pdfLaTeX: los otros no pueden guardar sus letras.
/// </summary>
public sealed partial class TexCompiler
{
    /// <summary>El preámbulo ya leído, las imágenes ya comprimidas y el código sin su preámbulo.</summary>
    private const string FormatFolder = "formato", PictureFolder = "imagenes", BodyFolder = "cuerpo";

    /// <summary>Un LaTeX que espera ocupa memoria: si se deja de escribir, se cierra.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    /// <summary>El preámbulo guardado, para cuál es y los archivos que leyó, con su fecha.</summary>
    private sealed record Quick(string Key, IReadOnlyList<(string File, DateTime Written)> Read)
    {
        public bool IsFresh => Read.All(r => File.GetLastWriteTimeUtc(r.File) == r.Written);
    }

    private Quick? _quick;

    /// <summary>El preámbulo de la última vez: mientras se está cambiando no se guarda.</summary>
    private string? _lastPreamble;

    /// <summary>Los que no se pueden guardar, o cambian el resultado.</summary>
    private readonly HashSet<string> _distrusted = new(StringComparer.Ordinal);

    /// <summary>Las imágenes de las que hay copia comprimida, con la fecha de la original; <c>false</c> si no le hacía falta.</summary>
    private readonly Dictionary<string, (string Source, DateTime Written, bool Copied)> _pictures = new(StringComparer.Ordinal);

    /// <summary>Dónde empieza el documento; -1 si no se sabe.</summary>
    private static int BodyOf(string code) => Begin().Match(code) is { Success: true } begin ? begin.Groups["begin"].Index : -1;

    private static string? KeyOf(Run run) => run.Program == "pdflatex" && run.Tex.Kind != TexKind.MiKTeX && BodyOf(run.Job.Code) is >= 0 and var at
        ? $"{run.Tex.Programs}\n{run.Job.Directory}\n{run.Job.Code[..at]}"
        : null;

    /// <summary>El preámbulo de este documento ya leído; <c>null</c> si no puede ser, o si aún no toca.</summary>
    /// <param name="build">Lo prepara aunque se acabe de cambiar.</param>
    private async Task<Quick?> QuickAsync(Run run, CancellationToken token, bool build = false)
    {
        var key = KeyOf(run);
        var settled = key == _lastPreamble;
        _lastPreamble = key;
        if (key is null || _distrusted.Contains(key))
        {
            return null;
        }

        if (_quick is { } known && known.Key == key && known.IsFresh)
        {
            if (build)
            {
                await PreparePicturesAsync(run, token).ConfigureAwait(false);
            }

            return known;
        }

        if (!settled && !build)
        {
            return null;
        }

        StopOwnReady();
        _quick = null;
        var folder = Path.Combine(_folder, FormatFolder);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "preambulo.tex"), run.Job.Code[..BodyOf(run.Job.Code)] + "\n\\csname dump\\endcsname\n", new UTF8Encoding(false), token).ConfigureAwait(false);
        await TexProcess.RunAsync(run.Tex.Find(run.Program)!, ["-ini", .. Safe, "-recorder", "-jobname=" + Name, "-output-directory=" + FormatFolder, "&pdflatex", FormatFolder + "/preambulo.tex"], _folder, TimeSpan.FromMinutes(2), Paths(run.Job, run.Tex), token).ConfigureAwait(false);
        var (log, list) = (Path.Combine(folder, Name + ".log"), Path.Combine(folder, Name + ".fls"));
        if (!File.Exists(Path.Combine(folder, Name + ".fmt")) || !File.Exists(list) || TexLog.Read(await File.ReadAllTextAsync(log, token).ConfigureAwait(false), Name).Any(i => i.IsError))
        {
            _distrusted.Add(key);
            return null;
        }

        var read = (await File.ReadAllLinesAsync(list, token).ConfigureAwait(false)).Where(l => l.StartsWith("INPUT ", StringComparison.Ordinal)).Select(l => Path.GetFullPath(Path.Combine(_folder, l[6..]))).Distinct();
        _quick = new(key, [.. read.Where(f => !f.StartsWith(folder, StringComparison.Ordinal)).Select(f => (f, File.GetLastWriteTimeUtc(f)))]);
        await PreparePicturesAsync(run, token).ConfigureAwait(false);
        return _quick;
    }

    /// <summary>Con este preámbulo no sirve: se compila de la manera corriente.</summary>
    private void Distrust()
    {
        StopOwnReady();
        if (_quick is { } quick)
        {
            _distrusted.Add(quick.Key);
        }

        _quick = null;
    }

    /// <summary>Pasadas rápidas hasta que las referencias no cambien.</summary>
    /// <returns><c>false</c> si algo falló; lo dirá mejor la pasada corriente.</returns>
    private async Task<bool> SettleAsync(Run run, CancellationToken token)
    {
        for (var i = 0; i < 5; i++)
        {
            var before = Notes();
            var pass = await PassAsync(run, PassKind.Quick, token).ConfigureAwait(false);
            if (pass.HasErrors || pass.Pdf is null)
            {
                Restore(before);
                return false;
            }

            if (!await BibliographyAsync(run.Job, run.Tex, token).ConfigureAwait(false) && !pass.Changed)
            {
                return true;
            }
        }

        return false;
    }

    private async Task RunQuickAsync(Run run, TimeSpan limit, CancellationToken token)
    {
        ForgetOldPictures(run.Job);

        // Cada línea del preámbulo deja la suya, para que LaTeX cuente las demás como en el código entero.
        var (code, at) = (run.Job.Code, BodyOf(run.Job.Code));
        var line = code.LastIndexOf('\n', Math.Max(at - 1, 0)) + 1;
        var folder = Path.Combine(_folder, BodyFolder);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, Name + ".tex"), string.Concat(Enumerable.Repeat("%\n", code.AsSpan(0, at).Count('\n'))) + new string(' ', at - line) + code[at..], new UTF8Encoding(false), token).ConfigureAwait(false);

        using var process = TakeReady(run) ?? StartReady(run);
        try
        {
            await process.StandardInput.WriteLineAsync($@"\nonstopmode\input {BodyFolder}/{Name}.tex ".AsMemory(), token).ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // Ya se cerró: no habrá PDF.
        }

        await TexProcess.FinishAsync(process, limit, token).ConfigureAwait(false);
        GetReady(run);
    }

    // ---- Uno que espera ----

    /// <summary>Un LaTeX abierto, con el preámbulo leído, esperando a que le digan qué leer.</summary>
    private sealed record Waiting(TexCompiler Owner, Quick Quick, Process Process, Timer Patience);

    private static readonly List<Waiting> Ready = [];

    private static Process StartReady(Run run, string folder) =>
        TexProcess.Start(run.Tex.Find(run.Program)!, [$"-fmt={FormatFolder}/{Name}", "-interaction=errorstopmode", "-file-line-error", "-no-shell-escape", "-jobname=" + Name, @"\relax"], folder, Paths(run.Job, run.Tex, PictureFolder));

    private Process StartReady(Run run) => StartReady(run, _folder);

    /// <summary>Deja uno abierto para la próxima vez.</summary>
    private void GetReady(Run run)
    {
        if (_quick is not { } quick || quick.Key != KeyOf(run))
        {
            return;
        }

        StopOwnReady();
        Process process;
        try
        {
            process = StartReady(run);
        }
        catch (IOException)
        {
            return; // Se intentará cuando haga falta, y entonces se dirá.
        }

        lock (Ready)
        {
            Ready.Add(new(this, quick, process, new Timer(_ => StopOwnReady(), null, Patience, Timeout.InfiniteTimeSpan)));
        }
    }

    private Process? TakeReady(Run run)
    {
        lock (Ready)
        {
            if (Ready.Find(w => w.Owner == this) is { } waiting && waiting.Quick == _quick && waiting.Quick.Key == KeyOf(run) && !waiting.Process.HasExited)
            {
                Ready.Remove(waiting);
                waiting.Patience.Dispose();
                return waiting.Process;
            }
        }

        StopOwnReady();
        return null;
    }

    private void StopOwnReady() => Stop(w => w.Owner == this);

    /// <summary>Cierra los que esperan: se va a cambiar o a borrar un LaTeX, y Windows no deja mientras esté abierto.</summary>
    internal static void StopReady() => Stop(_ => true);

    private static void Stop(Predicate<Waiting> which)
    {
        List<Waiting> found;
        lock (Ready)
        {
            found = Ready.FindAll(which);
            Ready.RemoveAll(which);
        }

        foreach (var (_, _, process, patience) in found)
        {
            patience.Dispose();
            using (process)
            {
                try
                {
                    process.Kill();
                    process.WaitForExit(2000);
                }
                catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Ya se había cerrado.
                }
            }
        }
    }

    // ---- Las imágenes ----

    /// <summary>
    /// pdfTeX copia tal cual una imagen corriente, pero una con transparencia la descomprime y la vuelve a comprimir en cada pasada,
    /// y eso tarda más que todo lo demás. Aquí se hace una vez: queda como un PDF de una página con el mismo nombre, que pdfTeX
    /// reconoce por su contenido y sí copia.
    /// </summary>
    private async Task PreparePicturesAsync(Run run, CancellationToken token)
    {
        var log = Path.Combine(_folder, Name + ".log");
        if (run.Tex.Find("pdftex") is not { } program || !File.Exists(log))
        {
            return;
        }

        var folder = Path.Combine(_folder, PictureFolder);
        foreach (var name in Used().Matches(await File.ReadAllTextAsync(log, token).ConfigureAwait(false)).Select(m => m.Groups["name"].Value.Trim('"')).Distinct())
        {
            var target = Path.GetFullPath(Path.Combine(folder, name));
            if (_pictures.ContainsKey(name) || !target.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || new[] { _folder, run.Job.Directory }.OfType<string>().Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists) is not { } source)
            {
                continue;
            }

            var written = File.GetLastWriteTimeUtc(source);
            var slow = IsSlow(source);
            if (slow)
            {
                // Con nombres suyos: el de la imagen puede llevar cualquier signo.
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, Path.Combine(folder, "entra.png"), overwrite: true);
                await File.WriteAllTextAsync(Path.Combine(folder, "copia.tex"), """
                    \pdfminorversion4 \pdfobjcompresslevel0
                    \pdfximage{entra.png}\setbox0\hbox{\pdfrefximage\pdflastximage}
                    \pdfhorigin0pt \pdfvorigin0pt \pdfpagewidth\wd0 \pdfpageheight\ht0
                    \shipout\box0 \end
                    """, token).ConfigureAwait(false);
                var made = Path.Combine(folder, "copia.pdf");
                await TexProcess.RunAsync(program, [.. Safe, "copia.tex"], folder, TimeSpan.FromMinutes(1), null, token).ConfigureAwait(false);
                slow = File.Exists(made);
                if (slow)
                {
                    File.Move(made, target, overwrite: true);
                }
            }

            _pictures[name] = (source, written, slow);
        }
    }

    /// <summary>Si la imagen cambió, su copia ya no vale.</summary>
    private void ForgetOldPictures(TexJob job)
    {
        foreach (var (name, picture) in _pictures.ToList())
        {
            var source = new[] { _folder, job.Directory }.OfType<string>().Select(f => Path.Combine(f, name)).FirstOrDefault(File.Exists);
            if (source != picture.Source || File.GetLastWriteTimeUtc(source) != picture.Written)
            {
                if (picture.Copied)
                {
                    File.Delete(Path.Combine(_folder, PictureFolder, name));
                }

                _pictures.Remove(name);
            }
        }
    }

    /// <summary>Un PNG que pdfTeX no puede copiar: con transparencia o entrelazado.</summary>
    private static bool IsSlow(string file)
    {
        Span<byte> head = stackalloc byte[29];
        using var stream = File.OpenRead(file);
        if (stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length || BinaryPrimitives.ReadUInt64BigEndian(head) != 0x89504E470D0A1A0A)
        {
            return false;
        }

        return head[25] >= 4 || head[28] != 0;
    }

    [GeneratedRegex(@"^[^%\n]*?(?<begin>\\begin\s*\{document\})", RegexOptions.Multiline)]
    private static partial Regex Begin();

    [GeneratedRegex(@"^File: (?<name>.+?\.png) Graphic file", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex Used();
}
