using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TeXSync.Distribution;

/// <summary>
/// Lo que Windows sabe de TeXSync: sus accesos directos, los archivos <c>.tsync</c> con su icono, su sitio en «Abrir con» y en
/// Aplicaciones instaladas. Todo es del usuario, así que no hace falta ser administrador.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsIntegration
{
    private const string Classes = @"Software\Classes\";
    private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TeXSync";
    private const string Project = "TeXSync.Proyecto";
    private const string Document = "TeXSync.Documento";
    private const int AssociationsChanged = 0x08000000;

    /// <summary>Lo que TeXSync también abre: sale en «Abrir con», sin quitarle el sitio al programa de siempre.</summary>
    private static readonly string[] AlsoOpens = [".tex", ".docx", ".pptx", ".pdf"];

    private static string StartMenu => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "TeXSync.lnk");

    private static string Desktop => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "TeXSync.lnk");

    /// <summary>La carpeta donde se instaló la última vez; <c>null</c> si no está instalado.</summary>
    public static string? InstalledFolder
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Uninstall);
            return key?.GetValue("InstallLocation") as string;
        }
    }

    public static bool HasDesktopShortcut => File.Exists(Desktop);

    public static void Register(Installation installation, bool desktopShortcut)
    {
        ArgumentNullException.ThrowIfNull(installation);
        var program = installation.Program;
        Class(Project, "Proyecto de TeXSync", Path.Combine(installation.Folder, "TeXSyncDocument.ico"));
        Class(Document, "Documento de TeXSync", program + ",0");
        using (var extension = Registry.CurrentUser.CreateSubKey(Classes + ".tsync"))
        {
            extension.SetValue(null, Project);
        }

        foreach (var extension in AlsoOpens)
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"{Classes}{extension}\OpenWithProgids");
            key.SetValue(Document, string.Empty);
        }

        using (var key = Registry.CurrentUser.CreateSubKey(Uninstall))
        {
            key.SetValue("DisplayName", "TeXSync");
            key.SetValue("DisplayVersion", installation.Version?.ToString() ?? string.Empty);
            key.SetValue("Publisher", "Alexis12240");
            key.SetValue("DisplayIcon", program);
            key.SetValue("InstallLocation", installation.Folder);
            key.SetValue("UninstallString", $"\"{program}\" --desinstalar");
            key.SetValue("URLInfoAbout", "https://github.com/Alexis12240/TeXSync");
            key.SetValue("EstimatedSize", (int)(new DirectoryInfo(installation.Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        Shortcut(StartMenu, program);
        if (desktopShortcut)
        {
            Shortcut(Desktop, program);
        }

        SHChangeNotify(AssociationsChanged, 0, 0, 0);

        void Class(string name, string description, string icon)
        {
            using var key = Registry.CurrentUser.CreateSubKey(Classes + name);
            key.SetValue(null, description);
            key.SetValue("FriendlyAppName", "TeXSync");
            using var picture = key.CreateSubKey("DefaultIcon");
            picture.SetValue(null, icon);
            using var command = key.CreateSubKey(@"shell\open\command");
            command.SetValue(null, $"\"{program}\" \"%1\"");
        }
    }

    /// <summary>Quita todo lo que puso <see cref="Register"/>.</summary>
    public static void Unregister()
    {
        using (var extension = Registry.CurrentUser.OpenSubKey(Classes + ".tsync", writable: true))
        {
            if (extension?.GetValue(null) as string == Project)
            {
                extension.DeleteValue(string.Empty, throwOnMissingValue: false);
            }
        }

        foreach (var extension in AlsoOpens)
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"{Classes}{extension}\OpenWithProgids", writable: true);
            key?.DeleteValue(Document, throwOnMissingValue: false);
        }

        foreach (var key in new[] { Classes + Project, Classes + Document, Uninstall })
        {
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }

        File.Delete(StartMenu);
        File.Delete(Desktop);
        SHChangeNotify(AssociationsChanged, 0, 0, 0);
    }

    private static unsafe void Shortcut(string path, string program)
    {
        var (type, wanted) = (new Guid("00021401-0000-0000-C000-000000000046"), typeof(IShellLink).GUID);
        Marshal.ThrowExceptionForHR(CoCreateInstance(type, 0, 1, wanted, out var pointer));
        try
        {
            var link = (IShellLink)new StrategyBasedComWrappers().GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.None);
            link.SetPath(program);
            link.SetWorkingDirectory(Path.GetDirectoryName(program)!);
            link.SetDescription("Editor de LaTeX, Word, PowerPoint y PDF");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid type, nint outer, uint context, in Guid wanted, out nint result);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int change, uint flags, nint first, nint second);
}

// Solo se llaman unos pocos, pero han de estar todos los anteriores y en su orden: Windows los busca por su posición.
[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("000214F9-0000-0000-C000-000000000046")]
internal partial interface IShellLink
{
    void GetPath(nint file, int length, nint data, uint flags);

    void GetIDList(out nint list);

    void SetIDList(nint list);

    void GetDescription(nint name, int length);

    void SetDescription(string name);

    void GetWorkingDirectory(nint folder, int length);

    void SetWorkingDirectory(string folder);

    void GetArguments(nint arguments, int length);

    void SetArguments(string arguments);

    void GetHotkey(out ushort key);

    void SetHotkey(ushort key);

    void GetShowCmd(out int show);

    void SetShowCmd(int show);

    void GetIconLocation(nint icon, int length, out int index);

    void SetIconLocation(string icon, int index);

    void SetRelativePath(string path, uint reserved);

    void Resolve(nint window, uint flags);

    void SetPath(string file);
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16), Guid("0000010b-0000-0000-C000-000000000046")]
internal partial interface IPersistFile
{
    void GetClassID(out Guid type);

    [PreserveSig]
    int IsDirty();

    void Load(string file, uint mode);

    void Save(string file, [MarshalAs(UnmanagedType.Bool)] bool remember);

    void SaveCompleted(string file);

    void GetCurFile(out nint file);
}
