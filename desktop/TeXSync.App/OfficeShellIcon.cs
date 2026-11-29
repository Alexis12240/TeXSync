using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Win32;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace TeXSync.App;

internal static class OfficeShellIcon
{
    internal static async Task<BitmapImage?> Load(string executable)
    {
        var key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + executable;
        var path = Registry.GetValue(@"HKEY_CURRENT_USER\" + key, "", null) as string
            ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + key, "", null) as string
            ?? $@"{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)}\Microsoft Office\root\Office16\{executable}";
        if (SHGetFileInfo(path, 0, out var shell, (uint)Marshal.SizeOf<ShellInfo>(), 0x100) == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            if (!GetIconInfo(shell.Icon, out var icon))
            {
                return null;
            }
            try
            {
                return await CopyImage(icon.Color);
            }
            finally
            {
                if (icon.Color != IntPtr.Zero) DeleteObject(icon.Color);
                if (icon.Mask != IntPtr.Zero) DeleteObject(icon.Mask);
            }
        }
        finally
        {
            DestroyIcon(shell.Icon);
        }
    }

    private static async Task<BitmapImage?> CopyImage(IntPtr color)
    {
        if (color == IntPtr.Zero || GetObject(color, Marshal.SizeOf<BitmapInfo>(), out var bitmap) == 0 ||
            bitmap.Width is < 1 or > 256 || bitmap.Height is < 1 or > 256)
        {
            return null;
        }
        var pixels = new byte[bitmap.Width * bitmap.Height * 4];
        var header = new DibHeader { Size = (uint)Marshal.SizeOf<DibHeader>(), Width = bitmap.Width,
            Height = -bitmap.Height, Planes = 1, BitCount = 32 };
        var dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            if (GetDIBits(dc, color, 0, (uint)bitmap.Height, pixels, ref header, 0) == 0 ||
                !Enumerable.Range(0, pixels.Length / 4).Any(index => pixels[index * 4 + 3] != 0))
            {
                return null;
            }
        }
        finally
        {
            DeleteDC(dc);
        }
        using var writer = new DataWriter();
        writer.WriteBytes(pixels);
        using var buffer = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8,
            bitmap.Width, bitmap.Height, BitmapAlphaMode.Premultiplied);
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetSoftwareBitmap(buffer);
        await encoder.FlushAsync();
        stream.Seek(0);
        var source = new BitmapImage();
        await source.SetSourceAsync(stream);
        return source;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellInfo
    {
        internal IntPtr Icon;
        internal int Index;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] internal string TypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] internal bool IsIcon;
        internal uint HotspotX, HotspotY;
        internal IntPtr Mask, Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal int Type, Width, Height, WidthBytes;
        internal ushort Planes, BitsPixel;
        internal IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DibHeader
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, SizeImage;
        internal int XPels, YPels;
        internal uint ColorsUsed, ColorsImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellInfo info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObject(IntPtr handle, int size, out BitmapInfo bitmap);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines,
        [Out] byte[] bits, ref DibHeader info, uint usage);
}
