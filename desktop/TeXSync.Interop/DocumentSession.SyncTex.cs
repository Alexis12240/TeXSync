// SPDX-License-Identifier: Apache-2.0
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using TeXSync.Protocol;

namespace TeXSync.Interop;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct PdfSyncRect(uint Page, float X, float Y, float Width, float Height);
public enum PdfSyncQuality { Exact, NearestLine, FallbackBlock, NotFound }
public enum PdfSyncNodeKind { Unknown, Paragraph, Heading, MathInline, MathBlock, Figure, Table, Citation, ListItem, Footnote, SlideFrame }
public readonly record struct PdfSourceSpan(uint StartByte, uint EndByte, uint StartLine, uint StartColumn, uint EndLine, uint EndColumn);
public sealed record PdfForwardMatch(PdfSyncQuality Quality, string? NodeId, PdfSyncNodeKind Kind,
    string? File, uint Line, IReadOnlyList<PdfSyncRect> Rectangles);
public sealed record PdfReverseMatch(PdfSyncQuality Quality, string? NodeId, PdfSyncNodeKind Kind,
    string? File, uint Line, uint Column, PdfSourceSpan? Span, IReadOnlyList<PdfSyncRect> Rectangles);

internal sealed class TsSyncTexHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private TsSyncTexHandle() : base(ownsHandle: true) { }

    protected override bool ReleaseHandle()
    {
        NativeMethods.texsync_synctex_unload(handle);
        return true;
    }
}

internal static unsafe partial class NativeMethods
{
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    internal static extern TsResultCode texsync_synctex_load(TsByteSlice sync, TsByteSlice source, TsByteSlice input,
        TsDocumentHandle document, out TsSyncTexHandle result);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    internal static extern void texsync_synctex_unload(nint handle);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    internal static extern TsResultCode texsync_synctex_forward(TsSyncTexHandle sync, TsByteSlice file,
        uint line, uint column, out TsByteSlice result);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    internal static extern TsResultCode texsync_synctex_reverse(TsSyncTexHandle sync, uint page, float x, float y,
        PdfSyncRect* selection, out TsByteSlice result);
}

public sealed partial class DocumentSession
{
    public unsafe SyncTexSnapshot LoadSyncTex(ReadOnlySpan<byte> sync, string source, string input)
    {
        var sourceBytes = Encoding.UTF8.GetBytes(source);
        var inputBytes = Encoding.UTF8.GetBytes(input);
        lock (gate)
        {
            fixed (byte* syncPtr = sync, sourcePtr = sourceBytes, inputPtr = inputBytes)
            {
                var status = NativeMethods.texsync_synctex_load(new((nint)syncPtr, (nuint)sync.Length),
                    new((nint)sourcePtr, (nuint)sourceBytes.Length), new((nint)inputPtr, (nuint)inputBytes.Length),
                    document, out var handle);
                if (status != TsResultCode.Ok)
                {
                    handle.Dispose();
                    throw new TeXSyncNativeException(status);
                }
                return new SyncTexSnapshot(handle);
            }
        }
    }

    public sealed class SyncTexSnapshot : IDisposable
    {
        private readonly TsSyncTexHandle handle;

        internal SyncTexSnapshot(TsSyncTexHandle handle) => this.handle = handle;

        public unsafe PdfForwardMatch Forward(uint line, uint column, string? file = null)
        {
            var name = file is null ? [] : Encoding.UTF8.GetBytes(file);
            fixed (byte* pointer = name)
            {
                var status = NativeMethods.texsync_synctex_forward(handle, new((nint)pointer, (nuint)name.Length),
                    line, column, out var output);
                return ReadResponse(status, output, static payload =>
                {
                    if (!payload.TryGet(out ForwardSyncResponse? match))
                    {
                        throw UnexpectedPayload();
                    }
                    return new PdfForwardMatch((PdfSyncQuality)match.Quality, match.NodeId,
                        (PdfSyncNodeKind)match.NodeKind, match.ResolvedFile, match.ResolvedLine, ReadRects(match.Rects));
                });
            }
        }

        public unsafe PdfReverseMatch Reverse(uint page, float x, float y, PdfSyncRect? selection = null)
        {
            var rect = selection.GetValueOrDefault();
            var status = NativeMethods.texsync_synctex_reverse(handle, page, x, y,
                selection.HasValue ? &rect : null, out var output);
            return ReadResponse(status, output, static payload =>
            {
                if (!payload.TryGet(out ReverseSyncResponse? match))
                {
                    throw UnexpectedPayload();
                }
                return new PdfReverseMatch((PdfSyncQuality)match.Quality, match.NodeId, (PdfSyncNodeKind)match.NodeKind,
                    match.SourceFile, match.Line, match.Column,
                    match.Span is { } span ? new(span.StartByte, span.EndByte, span.StartLine, span.StartCol,
                        span.EndLine, span.EndCol) : null, ReadRects(match.MatchedRects));
            });
        }

        private static PdfSyncRect[] ReadRects(IEnumerable<PdfRectPt>? rects) =>
            rects?.Select(rect => new PdfSyncRect(rect.Page, rect.X, rect.Y, rect.Width, rect.Height)).ToArray() ?? [];

        public void Dispose() => handle.Dispose();
    }
}
