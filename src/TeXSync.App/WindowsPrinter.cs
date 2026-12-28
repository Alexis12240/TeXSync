using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TeXSync.Pdfium;

namespace TeXSync.App;

/// <summary>
/// Imprime un PDF en Windows sin pasar por otro programa: le pide a la impresora el papel y la orientación de cada página, y PDFium
/// la dibuja en su contexto de dispositivo (GDI). El controlador de la impresora hace lo demás.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsPrinter
{
    /// <summary>La impresora predeterminada; <c>null</c> si no hay ninguna.</summary>
    public static string? Default()
    {
        var length = 0;
        _ = GetDefaultPrinter(null, ref length);
        var name = new char[Math.Max(length, 1)];
        return length > 0 && GetDefaultPrinter(name, ref length) ? new string(name).TrimEnd('\0') : null;
    }

    /// <summary>¿Imprime por las dos caras?</summary>
    public static bool CanDuplex(string printer) => DeviceCapabilities(printer, null, CapabilityDuplex, null, 0) == 1;

    /// <summary>
    /// Imprime el PDF y vuelve cuando Windows ya tiene todo el trabajo en su cola. Lanza <see cref="IOException"/>, con la causa, si no
    /// se pudo, y <see cref="OperationCanceledException"/> si se canceló, como al no elegir archivo en «Microsoft Print to PDF».
    /// </summary>
    public static void Print(byte[] pdf, string title, string printer, int copies, bool duplex)
    {
        var sizes = Sizes(pdf);
        if (!OpenPrinter(printer, out var handle, 0))
        {
            throw Failure(printer);
        }

        nint mode = 0, context = 0;
        try
        {
            var length = DocumentProperties(0, handle, printer, 0, 0, 0);
            if (length <= 0)
            {
                throw Failure(printer);
            }

            // Lo que la persona tenga elegido en las preferencias de la impresora, con lo de este documento encima.
            mode = Marshal.AllocHGlobal(length);
            if (DocumentProperties(0, handle, printer, mode, 0, ModeOut) < 0)
            {
                throw Failure(printer);
            }

            var papers = Papers(printer);
            var paper = PrintPaper.Choose(sizes[0].Width, sizes[0].Height, papers);

            // Las copias las hace la impresora, en orden, si sabe. Si no, se manda el documento varias veces en el mismo trabajo.
            var byPrinter = copies > 1 && DeviceCapabilities(printer, null, CapabilityCopies, null, 0) >= copies
                && (sizes.Count == 1 || DeviceCapabilities(printer, null, CapabilityCollate, null, 0) == 1);
            Mode.Set(mode, Mode.Copies, Mode.HasCopies, (short)(byPrinter ? copies : 1));
            Mode.Set(mode, Mode.Collate, Mode.HasCollate, 1);
            if (CanDuplex(printer))
            {
                Mode.Set(mode, Mode.Duplex, Mode.HasDuplex, (short)(duplex ? DuplexLongEdge : DuplexNone));
            }

            Mode.SetPaper(mode, paper);
            _ = DocumentProperties(0, handle, printer, mode, mode, ModeIn | ModeOut); // El controlador ajusta lo que no pueda.
            context = CreateDC("WINSPOOL", printer, 0, mode);
            if (context == 0)
            {
                throw Failure(printer);
            }

            var document = new DocumentInfo { Size = Marshal.SizeOf<DocumentInfo>(), Name = title };
            if (StartDoc(context, ref document) <= 0)
            {
                throw Marshal.GetLastPInvokeError() == Cancelled ? new OperationCanceledException() : Failure(printer);
            }

            try
            {
                var rounds = byPrinter ? 1 : copies;
                for (var round = 0; round < rounds; round++)
                {
                    for (var page = 0; page < sizes.Count; page++)
                    {
                        var next = PrintPaper.Choose(sizes[page].Width, sizes[page].Height, papers);
                        if (next != paper)
                        {
                            paper = next;
                            Mode.SetPaper(mode, paper);
                            _ = DocumentProperties(0, handle, printer, mode, mode, ModeIn | ModeOut);
                            if (ResetDC(context, mode) == 0)
                            {
                                throw Failure(printer);
                            }
                        }

                        Check(StartPage(context), printer);
                        Draw(pdf, page + 1, context);
                        Check(EndPage(context), printer);
                    }

                    if (duplex && sizes.Count % 2 == 1 && round < rounds - 1)
                    {
                        // El dorso de la última hoja, en blanco: la copia siguiente empieza en otra.
                        Check(StartPage(context), printer);
                        Check(EndPage(context), printer);
                    }
                }

                Check(EndDoc(context), printer);
            }
            catch
            {
                _ = AbortDoc(context);
                throw;
            }
        }
        finally
        {
            if (context != 0)
            {
                _ = DeleteDC(context);
            }

            Marshal.FreeHGlobal(mode);
            _ = ClosePrinter(handle);
        }
    }

    private static List<(double Width, double Height)> Sizes(byte[] pdf)
    {
        using var file = PdfFile.Open(pdf, out _) ?? throw new IOException("no se pudieron preparar las páginas.");
        var sizes = new List<(double, double)>();
        for (var number = 1; number <= file.PageCount; number++)
        {
            using var page = file.Page(number) ?? throw new IOException($"la página {number} está dañada.");
            sizes.Add((page.Width, page.Height));
        }

        return sizes.Count > 0 ? sizes : throw new IOException("el documento no tiene páginas.");
    }

    /// <summary>
    /// Dibuja una página. El PDF se abre para cada una: mientras está abierto nadie más puede usar PDFium, y la ventana se quedaría
    /// parada hasta acabar de imprimir.
    /// </summary>
    private static void Draw(byte[] pdf, int number, nint context)
    {
        using var file = PdfFile.Open(pdf, out _);
        using var page = file?.Page(number);
        if (page is null)
        {
            throw new IOException($"la página {number} está dañada.");
        }

        int Cap(int index) => GetDeviceCaps(context, index);
        var place = PrintPaper.Fit(page.Width, page.Height, (Cap(DotsX), Cap(DotsY)), (Cap(PaperWidth), Cap(PaperHeight)), (Cap(MarginX), Cap(MarginY)));

        if (page.Blends())
        {
            Paint(page, number, context, place, Cap(DotsX));
            return;
        }

        // PDFium no dibuja más allá del ancho y el alto imprimibles, contados desde el origen: el origen solo se mueve para dentro.
        _ = SetViewportOrgEx(context, Math.Max(place.X, 0), Math.Max(place.Y, 0), 0);
        var drawn = page.Print(context, Math.Min(place.X, 0), Math.Min(place.Y, 0), place.Width, place.Height, place.Turned);
        _ = SetViewportOrgEx(context, 0, 0, 0);
        if (!drawn)
        {
            throw new IOException($"no se pudo dibujar la página {number}.");
        }
    }

    /// <summary>
    /// La página como imagen, a unos 300 puntos por pulgada: con las transparencias ya mezcladas, que la impresora no sabe mezclar. Va por
    /// franjas para no ocupar de golpe la memoria de una hoja entera.
    /// </summary>
    private static void Paint(PdfPage page, int number, nint context, PrintPaper.Place place, int dpi)
    {
        const int resolution = 300, band = 256;
        var step = Math.Max((int)Math.Round((double)dpi / resolution), 1);
        var (width, height) = (Math.Max(place.Width / step, 1), Math.Max(place.Height / step, 1));
        var pixels = new byte[((width * 3) + 3) / 4 * 4 * band];
        for (var top = 0; top < height; top += band)
        {
            var rows = Math.Min(band, height - top);
            var header = new ImageHeader { Size = Marshal.SizeOf<ImageHeader>(), Width = width, Height = -rows, Planes = 1, Bits = 24 };
            const int copy = 0x00CC0020;
            if (!page.Paint(pixels, width, height, top, rows, place.Turned)
                || StretchDIBits(context, place.X, place.Y + (top * step), width * step, rows * step, 0, 0, width, rows, pixels, ref header, 0, copy) <= 0)
            {
                throw new IOException($"no se pudo dibujar la página {number}.");
            }
        }
    }

    private static List<(short Id, int Width, int Length)> Papers(string printer)
    {
        var count = DeviceCapabilities(printer, null, CapabilityPapers, null, 0);
        if (count <= 0 || DeviceCapabilities(printer, null, CapabilityPaperSize, null, 0) != count)
        {
            return [];
        }

        var ids = new short[count];
        var sizes = new int[count * 2]; // Un POINT por papel.
        _ = DeviceCapabilities(printer, null, CapabilityPapers, ids, 0);
        _ = DeviceSizes(printer, null, CapabilityPaperSize, sizes, 0);
        return [.. ids.Select((id, i) => (id, sizes[i * 2], sizes[(i * 2) + 1]))];
    }

    private static void Check(int result, string printer)
    {
        if (result <= 0)
        {
            throw Marshal.GetLastPInvokeError() == Cancelled ? new OperationCanceledException() : Failure(printer);
        }
    }

    private static IOException Failure(string printer)
    {
        const int accessDenied = 5, diskFull = 112, invalidName = 1801, unknownDriver = 1797, noSpooler = 1722, spoolerStopped = 1068;
        var error = Marshal.GetLastPInvokeError();
        return new IOException(error switch
        {
            accessDenied => $"Windows no te deja usar «{printer}».",
            diskFull => "no hay sitio en el disco para preparar la impresión.",
            invalidName => $"«{printer}» ya no está en este equipo.",
            unknownDriver => $"falta el controlador de «{printer}». Vuelve a instalar la impresora.",
            noSpooler or spoolerStopped => "el servicio de impresión de Windows está parado.",
            _ => $"«{printer}» no respondió{(error == 0 ? string.Empty : $" (error {error})")}. Revisa que esté encendida y conectada.",
        });
    }

    /// <summary>Los campos de <c>DEVMODEW</c> que se cambian. Detrás van los del controlador, así que se toca en su sitio.</summary>
    private static class Mode
    {
        public const int Copies = 86, Duplex = 94, Collate = 100;
        public const int HasCopies = 0x100, HasDuplex = 0x1000, HasCollate = 0x8000;
        private const int Fields = 72, Orientation = 76, PaperId = 78, PaperLength = 80, PaperWidth = 82;
        private const int HasOrientation = 1, HasPaperId = 2, HasPaperLength = 4, HasPaperWidth = 8, HasFormName = 0x10000;
        private const short UserPaper = 256;

        public static void Set(nint mode, int field, int flag, short value)
        {
            Marshal.WriteInt16(mode, field, value);
            Marshal.WriteInt32(mode, Fields, Marshal.ReadInt32(mode, Fields) | flag);
        }

        public static void SetPaper(nint mode, PrintPaper.Request paper)
        {
            Set(mode, Orientation, HasOrientation, (short)(paper.Landscape ? 2 : 1));
            Set(mode, PaperId, HasPaperId, paper.Id ?? UserPaper);
            Set(mode, PaperWidth, HasPaperWidth, paper.Width);
            Set(mode, PaperLength, HasPaperLength, paper.Length);

            // Con un papel de la impresora manda su número; las medidas y el nombre del formulario lo contradirían.
            var ignored = HasFormName | (paper.Id is null ? 0 : HasPaperWidth | HasPaperLength);
            Marshal.WriteInt32(mode, Fields, Marshal.ReadInt32(mode, Fields) & ~ignored);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocumentInfo
    {
        public int Size;
        public string Name;
        public string? Output;
        public string? DataType;
        public int Type;
    }

    /// <summary>Un <c>BITMAPINFOHEADER</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ImageHeader
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, Length, DotsX, DotsY, Colors, Important;
    }

    private const int ModeOut = 2, ModeIn = 8;
    private const short CapabilityPapers = 2, CapabilityPaperSize = 3, CapabilityDuplex = 7, CapabilityCopies = 18, CapabilityCollate = 22;
    private const int DuplexNone = 1, DuplexLongEdge = 2;
    private const int DotsX = 88, DotsY = 90, PaperWidth = 110, PaperHeight = 111, MarginX = 112, MarginY = 113;
    private const int Cancelled = 1223;

    [DllImport("winspool.drv", EntryPoint = "GetDefaultPrinterW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDefaultPrinter([Out] char[]? name, ref int length);

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenPrinter(string name, out nint printer, nint defaults);

    [DllImport("winspool.drv")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClosePrinter(nint printer);

    [DllImport("winspool.drv", EntryPoint = "DocumentPropertiesW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int DocumentProperties(nint window, nint printer, string name, nint output, nint input, int mode);

    [DllImport("winspool.drv", EntryPoint = "DeviceCapabilitiesW", CharSet = CharSet.Unicode)]
    private static extern int DeviceCapabilities(string printer, string? port, short capability, [Out] short[]? output, nint mode);

    [DllImport("winspool.drv", EntryPoint = "DeviceCapabilitiesW", CharSet = CharSet.Unicode)]
    private static extern int DeviceSizes(string printer, string? port, short capability, [Out] int[] output, nint mode);

    [DllImport("gdi32.dll", EntryPoint = "CreateDCW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDC(string driver, string device, nint port, nint mode);

    [DllImport("gdi32.dll", EntryPoint = "ResetDCW", SetLastError = true)]
    private static extern nint ResetDC(nint context, nint mode);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint context);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(nint context, int index);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetViewportOrgEx(nint context, int x, int y, nint previous);

    [DllImport("gdi32.dll")]
    private static extern int StretchDIBits(
        nint context, int x, int y, int width, int height, int fromX, int fromY, int fromWidth, int fromHeight, byte[] pixels, ref ImageHeader header, int usage, int operation);

    [DllImport("gdi32.dll", EntryPoint = "StartDocW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int StartDoc(nint context, ref DocumentInfo document);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int StartPage(nint context);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int EndPage(nint context);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int EndDoc(nint context);

    [DllImport("gdi32.dll")]
    private static extern int AbortDoc(nint context);
}
