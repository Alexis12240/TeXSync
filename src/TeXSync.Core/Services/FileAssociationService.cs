// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace TeXSync.Core.Services;

public static class FileAssociationService
{
    private const string Extension = ".tsync";
    private const string ProjectType = "TeXSync.Project";

    public static void Register(bool setDefault = false)
    {
        if (Environment.ProcessPath is not { } executable)
        {
            return;
        }

        try
        {
            using var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");
            using var project = classes.CreateSubKey(ProjectType);
            using var icon = project.CreateSubKey("DefaultIcon");
            using var open = project.CreateSubKey(@"shell\open\command");
            // Inspect the merged Classes view before creating a per-user extension key.
            using var effective = Registry.ClassesRoot.OpenSubKey(Extension);
            var hasDefault = !string.IsNullOrWhiteSpace(effective?.GetValue("") as string);
            using var extension = classes.CreateSubKey(Extension);
            using var openWith = extension.CreateSubKey("OpenWithProgids");

            var changed = SetString(project, "", "Proyecto TeXSync");
            changed |= SetString(icon, "", $"\"{AppContext.BaseDirectory}Assets\\TeXSyncDocument.ico\",0");
            changed |= SetString(open, "", $"\"{executable}\" \"%1\"");
            if (Array.IndexOf(openWith.GetValueNames(), ProjectType) < 0)
            {
                openWith.SetValue(ProjectType, Array.Empty<byte>(), RegistryValueKind.None);
                changed = true;
            }

            if (setDefault || !hasDefault)
            {
                changed |= SetString(extension, "", ProjectType);
            }

            if (changed)
            {
                SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED, SHCNF_IDLIST.
            }
        }
        catch (Exception error) when (!setDefault && error is (UnauthorizedAccessException or SecurityException))
        {
            Trace.TraceWarning("No se pudo registrar el tipo de archivo TeXSync: {0}", error.Message);
        }
    }

    public static bool IsAssociated()
    {
        using var choice = Registry.CurrentUser.OpenSubKey(
            @"SoftwareMicrosoftWindowsCurrentVersionExplorerFileExts.tsyncUserChoice");
        using var extension = Registry.ClassesRoot.OpenSubKey(Extension);
        return string.Equals(choice?.GetValue("ProgId") as string ?? extension?.GetValue("") as string,
            ProjectType, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SetString(RegistryKey key, string name, string value)
    {
        if (string.Equals(key.GetValue(name) as string, value, StringComparison.Ordinal))
        {
            return false;
        }
        key.SetValue(name, value, RegistryValueKind.String);
        return true;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);
}
