using System.Buffers;
using FlatSharp;
using TeXSync.Protocol;

namespace TeXSync.Interop;

public readonly record struct RenderedDocument(ulong Revision, string Text, float X, float Y, float Width);

public sealed class DocumentSession : IDisposable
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
            change.ImportedText ?? throw UnexpectedPayload());
    }

    public void SaveOfficeText(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".docx" => DocumentFormat.Docx,
            ".pptx" => DocumentFormat.Pptx,
            _ => throw new ArgumentException("Elige un archivo .docx o .pptx.", nameof(path)),
        };
        Dispatch(new Payload(new SaveDocument { Path = path, Format = format }),
            static change => change.Revision);
    }

    private unsafe T Dispatch<T>(Payload payload, Func<ChangeEvent, T> read)
    {
        var request = Serialize(payload);
        lock (gate)
        {
            fixed (byte* command = request)
            {
                var status = NativeMethods.ts_doc_dispatch(document, command, (nuint)request.Length, out var output);
                return ReadResponse(status, output, response =>
                    response.TryGet(out ChangeEvent? change)
                        ? read(change)
                        : throw UnexpectedPayload());
            }
        }
    }

    public unsafe RenderedDocument Render(float width)
    {
        if (!float.IsFinite(width) || width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        var request = Serialize(new Payload(new Viewport { Width = width }));
        lock (gate)
        {
            fixed (byte* pointer = request)
            {
                var slice = new TsByteSlice((nint)pointer, (nuint)request.Length);
                var status = NativeMethods.ts_doc_render(document, in slice, out var output);
                return ReadResponse(status, output, static payload =>
                    payload.TryGet(out DisplayList? frame)
                        ? new RenderedDocument(frame.Revision, frame.Text, frame.X, frame.Y, frame.Width)
                        : throw UnexpectedPayload());
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            document.Dispose();
        }
    }

    private static Span<byte> Serialize(Payload payload)
    {
        var message = new Message { Payload = payload };
        var bytes = new byte[Message.Serializer.GetMaxSize(message)];
        var length = Message.Serializer.Write(bytes, message);
        return bytes.AsSpan(0, length);
    }

    private static T ReadResponse<T>(TsResultCode status, TsByteSlice output, Func<Payload, T> read)
    {
        using var buffer = new NativeBuffer(output);
        if (status != TsResultCode.Ok)
        {
            throw new InvalidOperationException(status switch
            {
                TsResultCode.IoError => "No se pudo acceder al archivo. Comprueba los permisos y si está abierto en otra aplicación.",
                TsResultCode.InvalidDocument => "El contenido o el tamaño del archivo supera lo que admite este flujo de Office.",
                _ => $"El núcleo devolvió el código {(uint)status}."
            });
        }

        if (output.Pointer == 0 || output.Length < 8 || !buffer.GetSpan()[4..8].SequenceEqual("TSV1"u8))
        {
            throw new InvalidOperationException("El núcleo devolvió un mensaje inválido.");
        }

        // Complete the lazy read before Rust releases the memory.
        var message = Message.Serializer.Parse((ReadOnlyMemory<byte>)buffer.Memory);
        return read(message.Payload);
    }

    private static InvalidOperationException UnexpectedPayload() =>
        new("El núcleo devolvió un tipo de mensaje inesperado.");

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
            NativeMethods.ts_buffer_free(buffer);
            buffer = default;
        }
    }
}
