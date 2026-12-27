using System.Diagnostics;
using TeXSync.Distribution;

namespace TeXSync.Tex;

/// <summary>Ejecuta los programas de LaTeX sin ventana, con un tiempo máximo.</summary>
internal static class TexProcess
{
    /// <summary>Lo que escribió, y cómo terminó.</summary>
    /// <exception cref="TimeoutException">No terminó a tiempo; ya está cerrado.</exception>
    public static async Task<(int Exit, string Output)> RunAsync(string program, IReadOnlyList<string> arguments, string folder, TimeSpan limit, IReadOnlyDictionary<string, string>? environment, CancellationToken token)
    {
        var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new IOException($"No se pudo abrir {Path.GetFileName(program)}: {SystemErrors.Reason(exception)}", exception);
        }

        process.StandardInput.Close(); // Nadie va a contestarle.
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(limit);
        var (output, errors) = (process.StandardOutput.ReadToEndAsync(time.Token), process.StandardError.ReadToEndAsync(time.Token));
        try
        {
            await process.WaitForExitAsync(time.Token).ConfigureAwait(false);
            return (process.ExitCode, await output.ConfigureAwait(false) + await errors.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            token.ThrowIfCancellationRequested();
            throw new TimeoutException($"{Path.GetFileNameWithoutExtension(program)} tardó demasiado y se detuvo.");
        }
    }
}
