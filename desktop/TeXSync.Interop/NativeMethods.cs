using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TeXSync.Interop;

internal enum TsResultCode : uint
{
    Ok = 0,
    InvalidArg = 1,
    InternalError = 2,
    NotImplemented = 3,
    IoError = 4,
    InvalidDocument = 5,
    UnsupportedGlyph = 6,
    StaleRevision = 7,
    InvalidAcademicContent = 8,
    AcademicExportRequiresLatex = 9,
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct TsByteSlice
{
    internal readonly nint Pointer;
    internal readonly nuint Length;

    internal TsByteSlice(nint pointer, nuint length) => (Pointer, Length) = (pointer, length);
}

internal sealed class TsDocumentHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private TsDocumentHandle() : base(ownsHandle: true) { }

    protected override bool ReleaseHandle()
    {
        NativeMethods.ts_doc_free(handle);
        return true;
    }
}

internal static unsafe class NativeMethods
{
    private const string Library = "texsync_core";

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    internal static extern TsDocumentHandle ts_doc_new();

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    internal static extern TsResultCode ts_doc_dispatch(
        TsDocumentHandle document, byte* command, nuint length, out TsByteSlice result);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    internal static extern TsResultCode ts_doc_render(
        TsDocumentHandle document, in TsByteSlice viewport, out TsByteSlice result);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    internal static extern TsResultCode ts_doc_export(
        TsDocumentHandle document, uint formatId, out TsByteSlice result);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    internal static extern void ts_buffer_free(TsByteSlice result);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    internal static extern void ts_doc_free(nint document);
}
