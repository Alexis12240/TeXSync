using System.Diagnostics;
using TeXSync.Distribution;
using TeXSync.Tex;

namespace TeXSync.Setup;

/// <summary>Lo que se va a instalar y dónde, y cómo se hace. No sabe nada de la ventana.</summary>
internal sealed class Setup
{
    private const string Package = "TeXSync.zip";

    public Setup()
    {
        var previous = OperatingSystem.IsWindows() ? WindowsIntegration.InstalledFolder : null;
        Folder = previous ?? Installation.DefaultFolder;
        Previous = Target.Version;
        DesktopShortcut = Previous is null || (OperatingSystem.IsWindows() && WindowsIntegration.HasDesktopShortcut);
    }

    /// <summary>La versión que trae este instalador.</summary>
    public static AppVersion Version => AppVersion.Current;

    /// <summary>La que ya había; <c>null</c> si es la primera vez.</summary>
    public AppVersion? Previous { get; }

    /// <summary>La carpeta de TeXSync. Si se elige una que tiene otras cosas, va en una suya dentro.</summary>
    public string Folder
    {
        get;
        set => field = Installation.FolderIn(value);
    }

    public bool DesktopShortcut { get; set; }

    /// <summary>Descargar el LaTeX pequeño después de instalar.</summary>
    public bool Latex { get; set; } = TexEngine.CanInstall && TexEngine.Source == TexSource.None;

    public Installation Target => new(Folder);

    public void Install(IProgress<double>? progress = null)
    {
        using var package = typeof(Setup).Assembly.GetManifestResourceStream(Package) ?? throw new InvalidDataException("Este instalador no trae TeXSync dentro. Descárgalo otra vez.");
        var target = Target;
        target.Install(package, Version, progress);
        if (OperatingSystem.IsWindows())
        {
            WindowsIntegration.Register(target, DesktopShortcut);
        }
    }

    public void Launch() => Process.Start(new ProcessStartInfo(Target.Program) { UseShellExecute = false, WorkingDirectory = Installation.Outside })?.Dispose();
}
