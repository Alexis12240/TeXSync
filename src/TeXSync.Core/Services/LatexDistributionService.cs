// SPDX-License-Identifier: Apache-2.0
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace TeXSync.Core.Services;

public enum LatexDistributionKind { TinyTeX, TeXLive, MiKTeX }
public enum TinyTeXOperation { Install, Repair, Reinstall }

public sealed record LatexDistribution(LatexDistributionKind Kind, string Version, string Root, string Bin,
    bool Managed, bool HasPackageManager, string? ChktexVersion);

public sealed class LatexDistributionService : IDisposable
{
    private const string Bundle =
        "https://github.com/rstudio/tinytex-releases/releases/download/v2026.11/TinyTeX-1-windows-v2026.11.exe";
    private const string BundleSha256 = "375e8adec0177cd9ec6a1f8c76efe0c22b1a0c260e76a00386bcea52d88e5354";
    private const string Repository = "https://tlnet.yihui.org";
    private readonly SemaphoreSlim queue = new(1);
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(10),
    };

    private static string Local => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "latex");
    private static string ManagedRoot => Path.Combine(Local, "TinyTeX");
    public bool HasManagedDirectory => Directory.Exists(ManagedRoot);

    public async Task<LatexDistribution?> DetectAsync()
    {
        foreach (var bin in Candidates().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var pdfLatex = Path.Combine(bin, "pdflatex.exe");
            if (await ProbeAsync(pdfLatex, "--version").ConfigureAwait(false) is not { } version)
            {
                continue;
            }
            var root = Directory.GetParent(bin)?.Parent?.FullName ?? bin;
            var managed = string.Equals(root, ManagedRoot, StringComparison.OrdinalIgnoreCase);
            var kind = version.Contains("MiKTeX", StringComparison.OrdinalIgnoreCase)
                ? LatexDistributionKind.MiKTeX
                : managed || Path.GetFileName(root).Equals("TinyTeX", StringComparison.OrdinalIgnoreCase)
                    ? LatexDistributionKind.TinyTeX : LatexDistributionKind.TeXLive;
            var chktex = await ProbeAsync(Path.Combine(bin, "chktex.exe"), "--version").ConfigureAwait(false);
            return new(kind, version, root, bin, managed,
                kind != LatexDistributionKind.MiKTeX && File.Exists(Path.Combine(root, "tlpkg", "tlperl", "bin", "perl.exe")) &&
                File.Exists(Path.Combine(root, "texmf-dist", "scripts", "texlive", "tlmgr.pl")), chktex);
        }
        return null;
    }

    private static IEnumerable<string> Candidates()
    {
        yield return Path.Combine(ManagedRoot, "bin", "windows");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TinyTeX", "bin", "windows");
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var path = directory.Trim().Trim('"');
            if (Path.IsPathFullyQualified(path))
            {
                yield return path;
            }
        }
        foreach (var location in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ProgramFiles })
        {
            var root = Environment.GetFolderPath(location);
            yield return Path.Combine(root, "Programs", "MiKTeX", "miktex", "bin", "x64");
            yield return Path.Combine(root, "MiKTeX", "miktex", "bin", "x64");
        }
        var texlive = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "texlive");
        if (Directory.Exists(texlive))
        {
            foreach (var root in Directory.GetDirectories(texlive).OrderDescending(StringComparer.OrdinalIgnoreCase))
            {
                yield return Path.Combine(root, "bin", "windows");
                yield return Path.Combine(root, "bin", "win32");
            }
        }
    }

    public Task ManageTinyTeXAsync(TinyTeXOperation operation, IProgress<string>? log = null) => InQueue(async () =>
    {
        var pdfLatex = Path.Combine(ManagedRoot, "bin", "windows", "pdflatex.exe");
        if (operation == TinyTeXOperation.Install && HasManagedDirectory)
        {
            log?.Report("TinyTeX administrado ya está instalado.");
            return;
        }

        if (operation == TinyTeXOperation.Repair && HasManagedDirectory)
        {
            var current = new LatexDistribution(LatexDistributionKind.TinyTeX, "", ManagedRoot,
                Path.GetDirectoryName(pdfLatex)!, true, true, null);
            await RepairFormatsAsync(current, log).ConfigureAwait(false);
            await RunManagerAsync(current, ["check", "files"], log).ConfigureAwait(false);
            return;
        }

        var workspace = Path.Combine(Local, $"install-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workspace);
        var bundle = Path.Combine(workspace, "tinytex.exe");
        var backup = Path.Combine(workspace, "previous");
        try
        {
            log?.Report("Descargando TinyTeX-1…");
            await DownloadBundleAsync(bundle, log).ConfigureAwait(false);
            await using (var stream = File.OpenRead(bundle))
            {
                var hash = await SHA256.HashDataAsync(stream).ConfigureAwait(false);
                if (!Convert.ToHexString(hash).Equals(BundleSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("TinyTeX no coincide con el SHA-256 del catálogo.");
                }
            }
            log?.Report("Extrayendo la distribución verificada…");
            await RunAsync(bundle, ["-y"], workspace, log, TimeSpan.FromMinutes(3)).ConfigureAwait(false);
            var prepared = Path.Combine(workspace, "TinyTeX");
            var preparedBin = Path.Combine(prepared, "bin", "windows");
            await RunAsync(Path.Combine(preparedBin, "pdflatex.exe"), ["--version"], prepared, log).ConfigureAwait(false);
            await RepairFormatsAsync(new(LatexDistributionKind.TinyTeX, "", prepared, preparedBin,
                true, true, null), log).ConfigureAwait(false);

            if (Directory.Exists(ManagedRoot))
            {
                Directory.Move(ManagedRoot, backup);
            }
            try
            {
                Directory.Move(prepared, ManagedRoot);
            }
            catch
            {
                if (Directory.Exists(backup))
                {
                    Directory.Move(backup, ManagedRoot);
                }
                throw;
            }
            log?.Report($"TinyTeX listo en {ManagedRoot}");
        }
        finally
        {
            if (!Directory.Exists(backup) || Directory.Exists(ManagedRoot))
            {
                Directory.Delete(workspace, recursive: true);
            }
        }
    });

    private async Task DownloadBundleAsync(string path, IProgress<string>? log)
    {
        var uri = new Uri(Bundle);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        for (var redirects = 0; redirects < 5; redirects++)
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect or HttpStatusCode.MovedPermanently &&
                response.Headers.Location is { } location)
            {
                uri = new Uri(uri, location);
                if (uri.Scheme != Uri.UriSchemeHttps ||
                    uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                {
                    throw new InvalidDataException("El servidor de TinyTeX redirigió a un destino inesperado.");
                }
                continue;
            }
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var output = File.Create(path);
            var buffer = new byte[128 * 1024];
            long total = 0;
            for (var read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false); read != 0;
                read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false))
            {
                if ((total += read) > 100_000_000)
                {
                    throw new InvalidDataException("La descarga de TinyTeX excedió el tamaño esperado.");
                }
                await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                if (total % (8 * 1024 * 1024) < read)
                {
                    log?.Report($"Descargados {total / (1024 * 1024)} MB.");
                }
            }
            return;
        }
        throw new InvalidDataException("Demasiadas redirecciones al descargar TinyTeX.");
    }

    public Task<string[]> ListPackagesAsync(LatexDistribution distribution, bool installedOnly) => InQueue(async () =>
    {
        var arguments = installedOnly ? new[] { "info", "--only-installed", "--data", "name" }
            : new[] { "info", "--data", "name" };
        var lines = await RunManagerAsync(distribution, arguments).ConfigureAwait(false);
        if (installedOnly && !distribution.Managed && File.Exists(Path.Combine(Local, "texmf", "tlpkg", "texlive.tlpdb")))
        {
            lines = lines.Concat(await RunManagerAsync(distribution, arguments, userTree: true).ConfigureAwait(false)).ToArray();
        }
        return lines.Where(IsPackageName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    });

    public Task<string[]> FindMissingAsync(LatexDistribution distribution, string source, string? missingFile,
        string? projectRoot = null) =>
        InQueue(async () =>
        {
            var uncommented = Regex.Replace(source, @"(?<!\\)%[^\r\n]*", "");
            var files = Regex.Matches(uncommented,
                @"\\(?<kind>usepackage|RequirePackage|documentclass)\s*(?:\[[^\]]*\]\s*)?\{(?<names>[^{}]+)\}")
                .SelectMany(match => match.Groups["names"].Value.Split(',')
                    .Select(name => name.Trim() + (match.Groups["kind"].Value == "documentclass" ? ".cls" : ".sty")))
                .Where(IsPackageName).ToHashSet(StringComparer.Ordinal);
            var missing = new HashSet<string>(StringComparer.Ordinal);
            if (missingFile is not null && IsPackageName(missingFile))
            {
                missing.Add(missingFile);
            }
            foreach (var file in files)
            {
                try
                {
                    if (projectRoot is null || !File.Exists(Path.Combine(projectRoot, file)))
                    {
                        await RunAsync(Path.Combine(distribution.Bin, "kpsewhich.exe"), [file], distribution.Root).ConfigureAwait(false);
                    }
                }
                catch (InvalidOperationException)
                {
                    missing.Add(file);
                }
            }
            var packages = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in missing)
            {
                var package = await ResolvePackageAsync(distribution, file).ConfigureAwait(false);
                if (package is not null)
                {
                    packages.Add(package);
                }
            }
            return packages.Order(StringComparer.Ordinal).ToArray();
        });

    public Task InstallMissingFileAsync(LatexDistribution distribution, string file, IProgress<string>? log = null) =>
        InQueue(async () =>
        {
            var package = await ResolvePackageAsync(distribution, file).ConfigureAwait(false) ??
                throw new InvalidOperationException($"No se encontró un paquete de TeX Live para {file}.");
            await InstallPackagesCoreAsync(distribution, [package], log).ConfigureAwait(false);
            var resolved = await RunAsync(Path.Combine(distribution.Bin, "kpsewhich.exe"), [file], distribution.Root)
                .ConfigureAwait(false);
            if (!resolved.Any(line => line.Trim().Replace('\\', '/').EndsWith("/" + file, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"La distribución todavía no encuentra {file} después de instalar {package}.");
        });

    private static async Task<string?> ResolvePackageAsync(LatexDistribution distribution, string file)
    {
        if (!IsPackageName(file))
        {
            return null;
        }
        var matches = await RunManagerAsync(distribution, ["search", "--global", "--file", "/" + Regex.Escape(file) + "$"])
            .ConfigureAwait(false);
        return matches.Where(line => line.EndsWith(':') && IsPackageName(line[..^1]))
            .Select(line => line[..^1]).FirstOrDefault();
    }

    public bool CanInstallChktex(LatexDistribution distribution) => distribution.HasPackageManager ||
        distribution.Kind == LatexDistributionKind.MiKTeX && File.Exists(Path.Combine(distribution.Bin, "miktex.exe"));

    public Task InstallChktexAsync(LatexDistribution distribution, IProgress<string>? log = null) => InQueue(async () =>
    {
        if (distribution.Kind == LatexDistributionKind.MiKTeX)
        {
            await RunAsync(Path.Combine(distribution.Bin, "miktex.exe"), ["packages", "install", "chktex"],
                distribution.Root, log, TimeSpan.FromMinutes(5)).ConfigureAwait(false);
        }
        else
        {
            await InstallPackagesCoreAsync(distribution, ["chktex"], log).ConfigureAwait(false);
        }
    });

    public Task InstallPackagesAsync(LatexDistribution distribution, IEnumerable<string> packages, IProgress<string>? log = null) =>
        InQueue(() => InstallPackagesCoreAsync(distribution, packages, log));

    private static async Task InstallPackagesCoreAsync(LatexDistribution distribution, IEnumerable<string> packages,
        IProgress<string>? log)
    {
        var names = packages.Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length == 0 || names.Any(name => !IsPackageName(name)))
        {
            throw new ArgumentException("Selecciona paquetes de TeX Live válidos.", nameof(packages));
        }
        // Executables require the distribution's binary tree. Relocatable packages can use TEXMFHOME.
        var userTree = !distribution.Managed && !names.Contains("chktex", StringComparer.Ordinal);
        if (userTree && !File.Exists(Path.Combine(Local, "texmf", "tlpkg", "texlive.tlpdb")))
        {
            await RunManagerAsync(distribution, ["init-usertree"], log, userTree: true).ConfigureAwait(false);
        }
        await RunManagerAsync(distribution, ["install", .. names], log, userTree).ConfigureAwait(false);
    }

    private static Task<string[]> RunManagerAsync(LatexDistribution distribution, string[] arguments,
        IProgress<string>? log = null, bool userTree = false)
    {
        if (!distribution.HasPackageManager)
        {
            throw new InvalidOperationException("Esta distribución no ofrece tlmgr. Usa el administrador de MiKTeX.");
        }
        var perl = Path.Combine(distribution.Root, "tlpkg", "tlperl");
        var script = Path.Combine(distribution.Root, "texmf-dist", "scripts", "texlive", "tlmgr.pl");
        return RunAsync(Path.Combine(perl, "bin", "perl.exe"),
            [script, .. (userTree ? new[] { "--usermode", "--usertree", Path.Combine(Local, "texmf").Replace('\\', '/') } : []),
             "--repository", Repository, "--verify-repo=main", .. arguments], distribution.Root, log, TimeSpan.FromMinutes(5),
             distribution.Bin, Path.Combine(perl, "lib"));
    }

    private static Task<string[]> RepairFormatsAsync(LatexDistribution distribution, IProgress<string>? log) =>
        RunAsync(Path.Combine(distribution.Bin, "fmtutil-sys.exe"), ["--all"], distribution.Root, log, TimeSpan.FromMinutes(5));

    private static bool IsPackageName(string name) => Regex.IsMatch(name, @"\A[a-zA-Z0-9][a-zA-Z0-9._+-]{0,127}\z");

    private static async Task<string?> ProbeAsync(string executable, string argument)
    {
        if (!File.Exists(executable))
        {
            return null;
        }
        try
        {
            var lines = await RunAsync(executable, [argument], Path.GetDirectoryName(executable)!).ConfigureAwait(false);
            return lines.FirstOrDefault(line => line.Length > 0);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<string[]> RunAsync(string executable, string[] arguments, string directory,
        IProgress<string>? log = null, TimeSpan? timeout = null, string? distributionBin = null, string? perlLibrary = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        info.Environment["PATH"] = string.Join(';', Path.GetDirectoryName(executable), distributionBin,
            info.Environment.TryGetValue("PATH", out var inheritedPath) ? inheritedPath : null);
        if (perlLibrary is not null)
        {
            info.Environment["PERL5LIB"] = perlLibrary;
            info.Environment["LC_ALL"] = "C";
        }
        info.Environment["TEXMFHOME"] = Path.Combine(Local, "texmf");
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"No se pudo iniciar {executable}.");
        process.StandardInput.Close();
        using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(15));
        var output = ReadLinesAsync(process.StandardOutput);
        var errors = ReadLinesAsync(process.StandardError);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), output, errors).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            throw new InvalidOperationException($"Se agotó el tiempo de {Path.GetFileName(executable)}.");
        }
        var stderr = await errors.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(executable)} ({process.ExitCode}): " +
                string.Join(" ", stderr.Concat(await output.ConfigureAwait(false)).TakeLast(5)));
        }
        return [.. await output.ConfigureAwait(false), .. stderr];

        async Task<List<string>> ReadLinesAsync(StreamReader reader)
        {
            var lines = new List<string>();
            while (await reader.ReadLineAsync(deadline.Token).ConfigureAwait(false) is { } line)
            {
                var text = line.Trim();
                lines.Add(text);
                log?.Report(text);
            }
            return lines;
        }
    }

    private Task InQueue(Func<Task> action) => InQueue(async () =>
    {
        await action().ConfigureAwait(false);
        return true;
    });

    private async Task<T> InQueue<T>(Func<Task<T>> action)
    {
        await queue.WaitAsync().ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            queue.Release();
        }
    }

    public void Dispose()
    {
        http.Dispose();
        queue.Dispose();
    }
}
