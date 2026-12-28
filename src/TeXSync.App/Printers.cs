using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace TeXSync.App;

/// <summary>
/// Impresoras del sistema y envío de un PDF a una de ellas: en Windows, dibujándolo en ella (<see cref="WindowsPrinter"/>); en
/// macOS y Linux, con <c>lp</c> de CUPS.
/// </summary>
internal static class Printers
{
    /// <summary>Las impresoras instaladas y cuál es la predeterminada (o <c>null</c> si no se sabe).</summary>
    public static (IReadOnlyList<string> Names, string? Default) List()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var devices = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Devices");
                using var windows = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Windows");
                var names = devices?.GetValueNames().Order(StringComparer.CurrentCultureIgnoreCase).ToList() ?? [];
                var device = windows?.GetValue("Device") as string;
                return (names, device?.Split(',')[0]);
            }

            var printers = Run("lpstat", "-a").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')[0]).Distinct().ToList();
            var line = Run("lpstat", "-d");
            var colon = line.LastIndexOf(':');
            return (printers, colon >= 0 && line.Contains("destination", StringComparison.OrdinalIgnoreCase) ? line[(colon + 1)..].Trim() : null);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ([], null);
        }
    }

    /// <summary>¿Puede la impresora (o la predeterminada, con <c>null</c>) imprimir por las dos caras? Con CUPS se le pide siempre.</summary>
    public static bool CanDuplex(string? printer) =>
        !OperatingSystem.IsWindows() || ((printer ?? WindowsPrinter.Default()) is { } name && WindowsPrinter.CanDuplex(name));

    /// <summary>
    /// Manda el PDF a la impresora (o a la predeterminada, con <c>null</c>) tantas veces como copias; con
    /// <paramref name="duplex"/>, por las dos caras volteando por el borde largo. Devuelve qué se hizo. Lanza
    /// <see cref="IOException"/>, con la causa, si no se pudo, y <see cref="OperationCanceledException"/> si se canceló.
    /// </summary>
    public static Task<string> SendAsync(byte[] pdf, string title, string? printer, int copies, bool duplex = false) => Task.Run(() =>
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsPrinter.Print(pdf, title, printer ?? WindowsPrinter.Default() ?? throw new IOException("no hay ninguna impresora instalada."), copies, duplex);
        }
        else
        {
            Lp(pdf, title, printer, copies, duplex);
        }

        return $"Enviado a {printer ?? "la impresora predeterminada"}{(copies > 1 ? $": {copies} copias" : string.Empty)}.";
    });

    private static void Lp(byte[] pdf, string title, string? printer, int copies, bool duplex)
    {
        var arguments = new List<string> { "-n", copies.ToString(System.Globalization.CultureInfo.InvariantCulture), "-t", title, "-o", duplex ? "sides=two-sided-long-edge" : "sides=one-sided" };
        if (printer is not null)
        {
            arguments.AddRange(["-d", printer]);
        }

        Process lp;
        try
        {
            lp = Process.Start(new ProcessStartInfo("lp", arguments) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        }
        catch (Win32Exception)
        {
            throw new IOException("falta el sistema de impresión (CUPS).");
        }

        using (lp)
        {
            // Sin archivo, lp lee el documento de su entrada. Si se niega, la cierra antes de tiempo y lo que cuenta es su aviso.
            var error = lp.StandardError.ReadToEndAsync();
            var output = lp.StandardOutput.ReadToEndAsync();
            try
            {
                lp.StandardInput.BaseStream.Write(pdf);
                lp.StandardInput.Close();
            }
            catch (IOException)
            {
            }

            lp.WaitForExit();
            _ = output.Result;
            if (lp.ExitCode != 0)
            {
                throw new IOException(error.Result.Trim() is { Length: > 0 } said ? said : "la impresora no aceptó el documento.");
            }
        }
    }

    private static string Run(string program, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(3000);
        return output;
    }
}
