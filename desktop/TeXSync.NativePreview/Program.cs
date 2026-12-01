// SPDX-License-Identifier: Apache-2.0
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using TeXSync.Interop;
using Windows.Graphics;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var queue = DispatcherQueueController.CreateOnCurrentThread();
            using var preview = new NativeDocument();
            var smoke = args is ["--smoke"];
            if (smoke) preview.Smoke();
            var result = preview.Run(smoke);
            GC.KeepAlive(queue);
            if (result != 0) Console.Error.WriteLine($"El visor nativo terminó con código {result}.");
            else if (smoke) Console.WriteLine("Barra de título, cinta, zoom de la hoja, guardado y exportación PDF verificados.");
            return result;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}

internal sealed class NativeDocument : IDisposable
{
    private const string Sample = "Prueba de edición en la página.\n" +
        "Haz clic en un renglón para colocar el cursor.\n" +
        "El texto pasa al renglón siguiente al llegar al margen.\n" +
        "Pulsa Enter para comenzar un párrafo.\n" +
        "Acentos y tabuladores:\tcafé, oído y línea.";
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private readonly DocumentSession document = new();
    private AppWindow? window;
    private InputNonClientPointerSource? windowInput;

    internal NativeDocument() => document.SetText(Sample);

    internal int Run(bool smoke)
    {
        var api = new NativeApi(ReadDocument, ApplyText, Export, SaveProject, ConfigureTitleBar);
        var result = RunPreview(in api, smoke ? 1 : 0);
        GC.KeepAlive(api);
        return result;
    }

    private int ConfigureTitleBar(nint hwnd, nint regions, int count)
    {
        try
        {
            if (window is null)
            {
                if (!AppWindowTitleBar.IsCustomizationSupported())
                {
                    Console.Error.WriteLine("Windows no admite la barra de título integrada en este equipo.");
                    return 0;
                }
                var id = Win32Interop.GetWindowIdFromWindow(hwnd);
                window = AppWindow.GetFromWindowId(id);
                window.TitleBar.ExtendsContentIntoTitleBar = true;
                window.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
                window.TitleBar.ButtonBackgroundColor = Colors.Transparent;
                window.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            }
            windowInput ??= InputNonClientPointerSource.GetForWindowId(window.Id);
            if (windowInput is null)
            {
                Console.Error.WriteLine("No se pudo inicializar la entrada de la barra de título.");
                return 0;
            }

            if (regions != 0)
            {
                var rects = new RectInt32[count];
                for (var i = 0; i < count; i++)
                {
                    var bounds = Marshal.PtrToStructure<NativeRect>(regions + i * Marshal.SizeOf<NativeRect>());
                    rects[i] = new RectInt32(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
                }
                windowInput.SetRegionRects(NonClientRegionKind.Passthrough, rects);
            }

            return (window.TitleBar.Height << 16) | window.TitleBar.RightInset;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Barra de título: {error.Message}");
            return 0;
        }
    }

    internal void Smoke()
    {
        const string initial = "a😀b\nSegundo párrafo";
        const string replacement = "a😃b\nNuevo\tpárrafo\nSegundo párrafo";
        if (ApplyText(initial) == 0 || ApplyText(replacement.Replace("\n", "\r\n")) == 0 ||
            document.Render(600).Text != replacement)
            throw new InvalidOperationException("Falló la edición de rangos Unicode y saltos de párrafo.");

        // Use a font-supported sample for the independent export check.
        const string forPdf = "Edición nativa: café.\nSegundo párrafo.";
        if (ApplyText(forPdf) == 0) throw new InvalidOperationException("No se preparó el texto para exportar.");
        var path = Path.Combine(Path.GetTempPath(), $"texsync-{Guid.NewGuid():N}.pdf");
        try
        {
            if (Export(path) == 0) throw new InvalidOperationException("Falló la exportación.");
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[5];
            stream.ReadExactly(header);
            if (!header.SequenceEqual("%PDF-"u8)) throw new InvalidOperationException("La salida no es PDF.");
        }
        finally
        {
            File.Delete(path);
        }
        var project = Path.Combine(Path.GetTempPath(), $"texsync-{Guid.NewGuid():N}.tsync");
        try
        {
            if (SaveProject(project, "Prueba de TeXSync") == 0)
                throw new InvalidOperationException("No se pudo guardar el proyecto de prueba.");
            using var persisted = new DocumentSession();
            var reopened = persisted.OpenProject(project);
            if (reopened.Title != "Prueba de TeXSync" || reopened.Text != forPdf)
                throw new InvalidOperationException("No se conservaron el título y el texto.");
        }
        finally
        {
            File.Delete(project);
        }
        if (ApplyText(Sample) == 0) throw new InvalidOperationException("No se restauró el documento de prueba.");
    }

    private nint ReadDocument(out PaperInfo info)
    {
        info = default;
        try
        {
            var page = document.RenderPdfPage(0);
            info = new(page.Width, page.Height, page.FontSize);
            return Marshal.StringToBSTR(document.Render(page.Width).Text);
        }
        catch (Exception error) { Report(error); return 0; }
    }

    private int ApplyText(string text)
    {
        try
        {
            var current = document.Render(600);
            var before = current.Text.AsSpan();
            var normalized = text.ReplaceLineEndings("\n");
            var after = normalized.AsSpan();
            if (before.SequenceEqual(after)) return 1;

            var start = before.CommonPrefixLength(after);
            // A common high surrogate can be followed by a different low surrogate.
            if (start > 0 && char.IsHighSurrogate(before[start - 1])) start--;
            var oldEnd = before.Length;
            var newEnd = after.Length;
            while (oldEnd > start && newEnd > start && before[oldEnd - 1] == after[newEnd - 1])
            {
                oldEnd--;
                newEnd--;
            }
            // Likewise, a shared low surrogate must travel with its high surrogate.
            if (oldEnd < before.Length && char.IsLowSurrogate(before[oldEnd]))
            {
                oldEnd++;
                newEnd++;
            }
            var range = new PdfTextSelection(current.Revision,
                (uint)StrictUtf8.GetByteCount(before[..start]), (uint)StrictUtf8.GetByteCount(before[..oldEnd]),
                before[start..oldEnd].ToString());
            _ = StrictUtf8.GetByteCount(after[start..newEnd]);
            document.UpdatePdfText(range, after[start..newEnd].ToString());
            return 1;
        }
        catch (Exception error) { return Report(error); }
    }

    private int Export(string path)
    {
        try { document.SaveDocument(path); return 1; }
        catch (Exception error) { return Report(error); }
    }

    private int SaveProject(string path, string title)
    {
        try { document.SaveProject(path, title); return 1; }
        catch (Exception error) { return Report(error); }
    }

    private static int Report(Exception error)
    {
        Console.Error.WriteLine(error.Message);
        return 0;
    }

    public void Dispose() => document.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PaperInfo(float Width, float Height, float FontSize);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint DocumentReader(out PaperInfo info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ApplyDocument([MarshalAs(UnmanagedType.LPWStr)] string text);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ExportPdf([MarshalAs(UnmanagedType.LPWStr)] string path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SaveDocumentProject([MarshalAs(UnmanagedType.LPWStr)] string path,
        [MarshalAs(UnmanagedType.LPWStr)] string title);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ConfigureWindowTitleBar(nint hwnd, nint regions, int count);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeApi(DocumentReader ReadDocument, ApplyDocument ApplyText, ExportPdf Export,
        SaveDocumentProject SaveProject, ConfigureWindowTitleBar ConfigureTitleBar);

    [DllImport("texsync_native_preview", EntryPoint = "texsync_run_preview", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static extern int RunPreview(in NativeApi callbacks, int smoke);
}
