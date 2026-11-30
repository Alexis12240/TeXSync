// SPDX-License-Identifier: Apache-2.0
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TeXSync.Interop;

namespace TeXSync.Core.Services;

public sealed record CatalogFont(string Family, string File, string License = "SIL Open Font License");

public sealed class FontCatalogService
{
    public static IReadOnlyList<CatalogFont> Catalog { get; } = Array.AsReadOnly(new CatalogFont[]
    {
        new("IBM Plex Mono", "IBMPlexMono-Regular.ttf"),
        new("IBM Plex Serif", "IBMPlexSerif-Regular.ttf"),
        new("Fira Code", "FiraCode.ttf"),
        new("Inconsolata", "Inconsolata.ttf"),
        new("Libre Baskerville", "LibreBaskerville.ttf"),
        new("Inter", "Inter.ttf"),
        new("JetBrains Mono", "JetBrainsMono.ttf"),
        new("STIX Two Text", "STIXTwoText.ttf"),
        new("Latin Modern Roman", "lmroman10-regular.otf", "GUST Font License"),
        new("Libertinus Serif", "LibertinusSerif-Regular.otf"),
    });

    public static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "Fonts");

    private const string FontRegistry = @"SOFTWAREMicrosoftWindows NTCurrentVersionFonts";

    public bool IsDownloaded(CatalogFont font)
    {
        using var fonts = Registry.CurrentUser.OpenSubKey(FontRegistry);
        return File.Exists(Path.Combine(DirectoryPath, font.File)) &&
            string.Equals(fonts?.GetValue(RegistryName(font)) as string, Path.Combine(DirectoryPath, font.File),
                StringComparison.OrdinalIgnoreCase);
    }

    private static string RegistryName(CatalogFont font) =>
        $"{font.Family} ({(font.File.EndsWith(".otf", StringComparison.OrdinalIgnoreCase) ? "OpenType" : "TrueType")})";

    public Task DownloadAsync(CatalogFont font) => Task.Run(() =>
    {
        if (!Catalog.Contains(font))
        {
            throw new ArgumentException("La fuente no está en el catálogo.", nameof(font));
        }
        using var downloader = new DocumentSession();
        downloader.DownloadFont(font.Family, DirectoryPath);
        var path = Path.Combine(DirectoryPath, font.File);
        using var fonts = Registry.CurrentUser.CreateSubKey(FontRegistry);
        if (AddFontResource(path) == 0)
        {
            throw new InvalidOperationException($"Windows no pudo cargar {font.Family}.");
        }
        fonts.SetValue(RegistryName(font), path, RegistryValueKind.String);
        _ = SendNotifyMessage((nint)0xffff, 0x001d, 0, 0);
    });

    [DllImport("gdi32.dll", EntryPoint = "AddFontResourceW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AddFontResource(string file);

    [DllImport("user32.dll", EntryPoint = "SendNotifyMessageW", ExactSpelling = true)]
    private static extern bool SendNotifyMessage(nint hwnd, uint message, nuint wparam, nint lparam);
}
