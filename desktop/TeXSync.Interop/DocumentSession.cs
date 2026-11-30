using System.Buffers;
using System.Runtime.InteropServices;
using FlatSharp;
using TeXSync.Protocol;

namespace TeXSync.Interop;

public readonly record struct RenderedDocument(ulong Revision, string Text, float X, float Y, float Width);
public readonly record struct PdfTextRow(string Text, float X, float Baseline, float FontSize = 0);
public readonly record struct PdfFigurePlacement(uint Asset, float X, float Y, float Width, float Height);
public readonly record struct TableCellPlacement(uint Asset, uint Row, uint Column, float X, float Y, float Width, float Height);
public sealed record PdfPreview(ulong Revision, uint Page, uint Count, float Width, float Height,
    float FontSize, IReadOnlyList<PdfTextRow> Rows, IReadOnlyList<PdfFigurePlacement> Figures)
{
    public IReadOnlyList<TableCellPlacement> Cells { get; init; } = [];
}
public sealed record PdfPreviewPages(PdfPreview Current, PdfPreview? Previous, PdfPreview? Next);
public readonly record struct PdfTextSelection(ulong Revision, uint Start, uint End, string Text);

public sealed partial class DocumentSession : IDisposable
{
    private readonly TsDocumentHandle document;
    private readonly object gate = new();

    public DocumentSession()
    {
        document = NativeMethods.ts_doc_new();
        if (document.IsInvalid)
        {
            document.Dispose();
            throw new InvalidOperationException("No se pudo crear el documento.");
        }
    }

    public ulong SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Dispatch(new Payload(new EditCommand { Text = text }), static change => change.Revision);
    }

    public string ImportOfficeText(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Dispatch(new Payload(new ImportDocument { Path = path }), static change =>
            change.DocumentText ?? throw UnexpectedPayload());
    }

    public void SaveDocument(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".docx" => DocumentFormat.Docx,
            ".pptx" => DocumentFormat.Pptx,
            ".pdf" => DocumentFormat.Pdf,
            ".zip" => DocumentFormat.LatexProject,
            _ => throw new ArgumentException("Elige Word, PowerPoint, PDF o Proyecto LaTeX.", nameof(path)),
        };
        Dispatch(new Payload(new SaveDocument { Path = path, Format = format }),
            static change => change.Revision);
    }

    public PdfTextSelection? HitTestPdf(PdfPreview page, float x, float y) =>
        DispatchPayload<PdfTextSelection?>(new Payload(new HitTestPdf
        {
            Revision = page.Revision,
            Page = page.Page,
            X = x,
            Y = y,
        }), static response =>
        {
            if (!response.TryGet(out PdfHit? hit))
            {
                throw UnexpectedPayload();
            }
            return hit.Text is { } text
                ? new PdfTextSelection(hit.Revision, hit.Start, hit.End, text)
                : null;
        });

    public string ReplacePdfText(PdfTextSelection selection, string text) => UpdatePdfText(selection, text).Text;

    public (ulong Revision, string Text) UpdatePdfText(PdfTextSelection selection, string text) =>
        Dispatch(new Payload(new ReplaceText
        {
            Revision = selection.Revision,
            Start = selection.Start,
            End = selection.End,
            Text = text,
        }), static change => (change.Revision, change.DocumentText ?? throw UnexpectedPayload()));

    private T Dispatch<T>(Payload payload, Func<ChangeEvent, T> read) =>
        DispatchPayload(payload, response => response.TryGet(out ChangeEvent? change)
            ? read(change)
            : throw UnexpectedPayload());

    private T DispatchPayload<T>(Payload payload, Func<Payload, T> read) =>
        SendRequest(payload, read);

    public RenderedDocument Render(float width)
    {
        if (!float.IsFinite(width) || width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        return RenderFrame(new Viewport { Width = width }, static frame =>
            new RenderedDocument(frame.Revision, frame.Text, frame.X, frame.Y, frame.Width));
    }

    public PdfPreview RenderPdfPage(uint page) =>
        RenderFrame(new Viewport { Paginated = true, Page = page }, static frame =>
        {
            var layout = frame.PdfPage ?? throw UnexpectedPayload();
            var rows = layout.Lines.Select(line => new PdfTextRow(line.Text, line.X, line.Baseline, line.FontSize)).ToArray();
            var figures = layout.Figures?.Select(figure => new PdfFigurePlacement(
                figure.Asset, figure.X, figure.Y, figure.Width, figure.Height)).ToArray() ?? [];
            return new PdfPreview(frame.Revision, layout.Number, layout.Count, layout.Width, layout.Height,
                layout.FontSize, Array.AsReadOnly(rows), Array.AsReadOnly(figures))
            {
                Cells = Array.AsReadOnly(layout.Cells?.Select(cell => new TableCellPlacement(
                    cell.Asset, cell.Row, cell.Column, cell.X, cell.Y, cell.Width, cell.Height)).ToArray() ?? []),
            };
        });

    public PdfPreviewPages RenderPdfPages(uint page, CancellationToken cancellationToken)
    {
        // All three calls must see the same revision. RenderPdfPage reenters this monitor.
        lock (gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = RenderPdfPage(page);
            cancellationToken.ThrowIfCancellationRequested();
            var previous = current.Page > 0 ? RenderPdfPage(current.Page - 1) : null;
            cancellationToken.ThrowIfCancellationRequested();
            var next = current.Page + 1 < current.Count ? RenderPdfPage(current.Page + 1) : null;
            cancellationToken.ThrowIfCancellationRequested();
            return new(current, previous, next);
        }
    }

    private T RenderFrame<T>(Viewport viewport, Func<DisplayList, T> read) =>
        SendRequest(new Payload(viewport), payload => payload.TryGet(out DisplayList? frame)
            ? read(frame)
            : throw UnexpectedPayload(), render: true);

    public void Dispose()
    {
        lock (gate)
        {
            document.Dispose();
        }
    }

    private unsafe T SendRequest<T>(Payload payload, Func<Payload, T> read, bool render = false)
    {
        var message = new Message { Payload = payload };
        var capacity = Message.Serializer.GetMaxSize(message);
        var bytes = ArrayPool<byte>.Shared.Rent(capacity);
        try
        {
            var request = bytes.AsSpan(0, capacity);
            request.Clear();
            var length = (nuint)Message.Serializer.Write(request, message);
            lock (gate)
            {
                TsResultCode status;
                TsByteSlice output;
                fixed (byte* pointer = request)
                {
                    if (render)
                    {
                        var viewport = new TsByteSlice((nint)pointer, length);
                        status = NativeMethods.ts_doc_render(document, in viewport, out output);
                    }
                    else
                    {
                        status = NativeMethods.ts_doc_dispatch(document, pointer, length, out output);
                    }
                }
                return ReadResponse(status, output, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
        }
    }

    private static T ReadResponse<T>(TsResultCode status, TsByteSlice output, Func<Payload, T> read)
    {
        Payload payload;
        using (var buffer = new NativeBuffer(output))
        {
            if (status != TsResultCode.Ok)
            {
                throw new TeXSyncNativeException(status);
            }
            if (output.Pointer == 0 || output.Length < 8 || output.Length > int.MaxValue ||
                !buffer.GetSpan()[4..8].SequenceEqual("TSV1"u8))
            {
                throw new InvalidOperationException("El núcleo devolvió un mensaje inválido.");
            }

            // Only the Greedy reader is generated. Its payload owns all deserialized data.
            payload = Message.Serializer.Parse((ReadOnlyMemory<byte>)buffer.Memory).Payload;
        }
        return read(payload);
    }

    private static InvalidOperationException UnexpectedPayload() =>
        new("El núcleo devolvió un tipo de mensaje inesperado.");

    // Greedy gives each byte vector its own managed array. Reuse it when it is the full vector.
    private static byte[] TakeResponseBytes(ReadOnlyMemory<byte> bytes) =>
        MemoryMarshal.TryGetArray(bytes, out var segment) && segment.Array is { } array &&
        segment.Offset == 0 && segment.Count == array.Length ? array : bytes.ToArray();

    private sealed unsafe class NativeBuffer(TsByteSlice slice) : MemoryManager<byte>
    {
        private TsByteSlice buffer = slice;

        public override Span<byte> GetSpan() => new((void*)buffer.Pointer, checked((int)buffer.Length));

        public override MemoryHandle Pin(int elementIndex = 0)
        {
            if ((uint)elementIndex > buffer.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(elementIndex));
            }

            return new MemoryHandle((byte*)buffer.Pointer + elementIndex);
        }

        public override void Unpin() { }

        protected override void Dispose(bool disposing)
        {
            var released = buffer;
            buffer = default;
            if (released.Pointer != 0)
            {
                NativeMethods.ts_buffer_free(released);
            }
        }
    }
}
