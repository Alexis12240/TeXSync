using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace TeXSync.App;

/// <summary>
/// Impresoras del sistema y envío de un PDF a una de ellas, sin controlador de impresión propio: en Windows, el programa
/// de PDF del sistema con el verbo <c>printto</c>; en macOS y Linux, <c>lp</c> de CUPS.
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

    /// <summary>Si el sistema puede pedir a la impresora que imprima por las dos caras (CUPS, con <c>lp -o sides</c>).</summary>
    public static bool CanDuplex => !OperatingSystem.IsWindows();

    /// <summary>
    /// Manda el PDF a la impresora (o a la predeterminada, con <c>null</c>) tantas veces como copias; con
    /// <paramref name="duplex"/>, por las dos caras volteando por el borde largo. Devuelve qué se hizo.
    /// </summary>
    public static string Send(string path, string? printer, int copies, bool duplex = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            var arguments = new List<string> { "-n", copies.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            if (duplex)
            {
                arguments.AddRange(["-o", "sides=two-sided-long-edge"]);
            }

            if (printer is not null)
            {
                arguments.AddRange(["-d", printer]);
            }

            arguments.Add(path);
            using var lp = Process.Start(new ProcessStartInfo("lp", arguments) { UseShellExecute = false });
            return Sent(printer, copies);
        }

        try
        {
            for (var copy = 0; copy < copies; copy++)
            {
                using var print = Process.Start(printer is null
                    ? new ProcessStartInfo(path) { UseShellExecute = true, Verb = "print" }
                    : new ProcessStartInfo(path) { UseShellExecute = true, Verb = "printto", Arguments = $"\"{printer}\"" });
            }

            return Sent(printer, copies);
        }
        catch (Win32Exception)
        {
            // El programa de PDF no imprime sin abrirse (Edge, por ejemplo): se abre y se imprime desde él.
            using var open = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return "Abierto en el visor de PDF para imprimirlo.";
        }
    }

    private static string Sent(string? printer, int copies) =>
        $"Enviado a {(printer is null ? "la impresora predeterminada" : printer)}{(copies > 1 ? $": {copies} copias" : string.Empty)}.";

    private static string Run(string program, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(3000);
        return output;
    }
}
