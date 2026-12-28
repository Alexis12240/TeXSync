using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using TeXSync.Distribution;

namespace TeXSync.App;

/// <summary>
/// Dónde está cada archivo y cómo llevárselo: abrir su carpeta con él elegido, copiar su ruta y copiar el archivo, para pegarlo en
/// otra carpeta, un correo o un chat. Está igual en Archivo, el nombre del documento, los recientes, el panel Archivos y las pestañas.
/// </summary>
public sealed partial class MainWindow
{
    private const string FolderIcon = "\ue2c8";
    private const string PathIcon = "\ue157";
    private const string CopyIcon = "\ue14d";

    private void BuildPlaces()
    {
        foreach (var (icon, name, act) in PlaceCommands(() => _path))
        {
            FilePlaces.Children.Add(SidePieces.Button(icon, name, name, act));
        }

        foreach (var part in new Control[] { DocumentTitleName, DocumentTitleExtension })
        {
            part.ContextFlyout = AtPointer(new GalleryFlyout(action => action(), menu =>
            {
                menu.Command("\ue3c9", "Cambiar el nombre", EditName, HasContent);
                if (_path is { } path)
                {
                    FillPlaces(menu, path);
                }
            }));
        }

        Home.FillPlaces = FillPlaces;
        _files.FillPlaces = (menu, entry) =>
        {
            if (entry.Kind == FileKind.Main && _path is { } path)
            {
                FillPlaces(menu, path);
            }
            else if (entry is { Kind: not FileKind.Main, Path: { } inside } && _file?.IsOwner == true)
            {
                // Lo de dentro de un proyecto está suelto solo mientras se usa: esa carpeta no es de nadie.
                menu.Rule();
                menu.Command(CopyIcon, "Copiar el archivo", () => _ = CopyFileAsync(inside, "Pégalo antes de cerrar este proyecto."));
            }
            else if (entry is { Kind: not FileKind.Main, Path: { } beside })
            {
                FillPlaces(menu, beside);
            }
        };
    }

    private void FillPlaces(Gallery menu, string path)
    {
        menu.Rule();
        foreach (var (icon, name, act) in PlaceCommands(() => path))
        {
            menu.Command(icon, name, act);
        }
    }

    private IEnumerable<(string Icon, string Name, Action Do)> PlaceCommands(Func<string?> path)
    {
        yield return (FolderIcon, "Abrir la carpeta", () => With(ShowInFolder));
        yield return (PathIcon, "Copiar la ruta", () => With(file => _ = CopyPathAsync(file)));
        yield return (CopyIcon, "Copiar el archivo", () => With(file => _ = CopyFileAsync(file)));

        void With(Action<string> act)
        {
            if (path() is { } file)
            {
                act(Path.GetFullPath(file));
            }
        }
    }

    /// <summary>Lo que pasó, donde se vea: en Archivo no hay barra de estado.</summary>
    private void SayPlace(string text)
    {
        Status.Text = text;
        if (FilePanel.IsVisible)
        {
            FileStateText.Text = text;
        }
    }

    private void ShowInFolder(string path)
    {
        var folder = Path.GetDirectoryName(path);
        var there = File.Exists(path);
        if (folder is null || !Directory.Exists(folder))
        {
            SayPlace($"Ya no existe esa carpeta: {folder ?? path}");
            return;
        }

        try
        {
            using var process = Process.Start(FolderCall(path, folder, there));
            SayPlace(there ? $"Se abrió la carpeta de {Path.GetFileName(path)}." : $"{Path.GetFileName(path)} ya no está en esa carpeta.");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            SayPlace($"No se pudo abrir la carpeta: {SystemErrors.Reason(exception)}");
        }
    }

    /// <summary>En Windows y macOS, la carpeta con el archivo elegido; en Linux cada escritorio tiene el suyo, así que solo la carpeta.</summary>
    private static ProcessStartInfo FolderCall(string path, string folder, bool there) =>
        there && OperatingSystem.IsWindows()
            // El Explorador lee la línea a su modo: las comillas van tras la coma, y no alrededor de todo.
            ? new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\"")
            : there && OperatingSystem.IsMacOS() ? new ProcessStartInfo("open", ["-R", path])
            : new ProcessStartInfo(new Uri(folder).AbsoluteUri) { UseShellExecute = true };

    internal async Task CopyPathAsync(string path)
    {
        if (Clipboard is { } clipboard && await TryCopyAsync(clipboard, () => clipboard.SetTextAsync(path)))
        {
            SayPlace($"Ruta copiada: {path}");
        }
    }

    /// <param name="note">Lo que hay que saber antes de pegarlo.</param>
    internal async Task CopyFileAsync(string path, string? note = null)
    {
        if (await StorageProvider.TryGetFileFromPathAsync(path) is not { } file)
        {
            SayPlace($"{Path.GetFileName(path)} ya no está en esa carpeta.");
            return;
        }

        if (Clipboard is { } clipboard && await TryCopyAsync(clipboard, () => clipboard.SetFileAsync(file)))
        {
            // Lo que se copia es el archivo, no lo que se ve: quien lo pega lo lee entonces del disco.
            SayPlace($"Se copió {file.Name}, listo para pegar."
                + (HasUnsaved(path) ? " Tiene cambios sin guardar: se pega lo último guardado." : string.Empty)
                + (note is null ? string.Empty : " " + note));
        }
    }

    private async Task<bool> TryCopyAsync(IClipboard clipboard, Func<Task> copy)
    {
        try
        {
            await copy();
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or TimeoutException or IOException)
        {
            SayPlace("No se pudo copiar: otro programa está usando el portapapeles. Vuelve a intentarlo.");
            return false;
        }

        try
        {
            await clipboard.FlushAsync(); // Windows pide lo copiado al pegarlo: sin esto se perdería al cerrar TeXSync.
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Ya está copiado: se puede pegar mientras TeXSync siga abierto.
        }

        return true;
    }

    /// <summary>¿Alguna ventana tiene ese archivo con cambios que aún no están en el disco?</summary>
    private bool HasUnsaved(string path) => OpenWindows().Any(window =>
    {
        window.FlushCode();
        return (window._path is { } open && SamePath(open, path) && window.Edited)
            || (window._sideText is { Entry.Path: { } side } text && SamePath(side, path) && text.Editor.Text != text.Text);
    });
}
