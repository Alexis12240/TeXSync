using Avalonia;
using Avalonia.Headless;

namespace TeXSync.Tests;

/// <summary>Plataforma de Avalonia sin ventanas, con Skia real: mide texto y decodifica imágenes igual que la app.</summary>
internal static class Headless
{
    private static readonly Lazy<bool> Platform = new(() =>
    {
        AppBuilder.Configure<Application>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        return true;
    });

    public static void Start() => _ = Platform.Value;
}
