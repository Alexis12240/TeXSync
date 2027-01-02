using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using TeXSync.Model;
using TeXSync.Rendering;
using Border = Avalonia.Controls.Border;
using Image = Avalonia.Controls.Image;

namespace TeXSync.App;

/// <summary>
/// El gestor de archivos y lo que se abre desde él, sobre el documento: una imagen en grande o un archivo de texto que se
/// puede cambiar. En la carpeta de alguien solo se añade; cambiar de nombre y eliminar es cosa de los proyectos.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Con más, la carpeta no es la de un documento: es la de descargas, por ejemplo.</summary>
    private const int MostFiles = 400;

    /// <summary>Como los ordena Windows: «figura 2» va antes que «figura 10».</summary>
    private static readonly StringComparer ByName = StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private readonly FilesPanel _files = new();
    private ResourceSet? _filesOf;

    /// <summary>El archivo de texto que se está cambiando, y cómo estaba.</summary>
    private (FileEntry Entry, CodeEditor Editor, string Text)? _sideText;

    private void BuildFilesPanel()
    {
        FilesBar.Child = _files;
        FilesButton.Click += (_, _) => ToggleFiles();
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.D1, KeyModifiers.Alt), Command = new Command(ToggleFiles) });
        CloseFileButton.Click += (_, _) => CloseSideFile();
        SaveFileButton.Click += (_, _) => SaveSideFile();
        FilePane.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseSideFile();
                e.Handled = true;
            }
        };
        _files.Close = () => Settings.Files = false;
        _files.Add = PickFiles;
        _files.Dropped = AddFiles;
        _files.Opened = OpenEntry;
        _files.Inserted = InsertEntry;
        _files.Renamed = (entry, name) => ChangeFiles(file => file.RenameFile(entry.Relative, name), $"Ahora se llama {name}." + (IsLatex && _code.Text.Contains(Path.ChangeExtension(entry.Relative, null), StringComparison.Ordinal) ? " Cambia también su nombre en el código." : string.Empty));
        _files.Deleted = entry => ChangeFiles(file => file.DeleteFile(Pages.Document!, entry.Relative, Author), $"Se eliminó {entry.Name}. Sigue en las versiones anteriores del historial.");

        // Las imágenes que se ponen en la página también son archivos del documento.
        Pages.DocumentChanged += (_, _) =>
        {
            if (FilesBar.IsVisible && !ReferenceEquals(Pages.Document?.Resources, _filesOf))
            {
                SyncFiles();
            }
        };
        ShowFiles();
    }

    private void ToggleFiles()
    {
        if (_pdf is not null)
        {
            return;
        }

        if (NavigationPane.IsVisible)
        {
            Settings.Files = true;
            CloseNavigation();
            return;
        }

        Settings.Files = !Settings.Files;
    }

    private void ShowFiles() => Rearrange(() =>
    {
        // La navegación ocupa el mismo sitio: mientras está, los archivos esperan detrás.
        var shows = Settings.Files && !NavigationPane.IsVisible && _pdf is null;
        FilesButton.Classes.Set("on", shows);
        if (shows && !FilesBar.IsVisible)
        {
            if (SideContent is not null)
            {
                CloseSidePanel();
            }
        }

        FilesBar.IsVisible = shows;
        SyncFiles();
    });

    /// <summary>Pone al día la lista, si está a la vista.</summary>
    private void SyncFiles()
    {
        var turn = ++_filesTurn;
        if (!FilesBar.IsVisible || Pages.Document is not { } document)
        {
            return;
        }

        _filesOf = document.Resources;
        List<FileEntry> entries = [];
        var owned = _file?.IsOwner == true;
        if (_file is { } file)
        {
            entries.Add(new FileEntry(FileKind.Main, owned ? _name : Path.GetFileName(file.Path), string.Empty, file.DocumentPath, 0, 0, null));
            if (owned || IsLatex)
            {
                AddFolder(entries, file.Home, file.Home, 0, file.DocumentPath, IsLatex);
            }
        }

        if (!owned && !IsLatex)
        {
            _ = ListAsync(entries, document.Resources, _file, turn);
            if (_file is { } shown && _filesListed == shown.Path)
            {
                return; // Ya se ve su lista: se cambia entera al tener la nueva.
            }
        }
        else if (!IsLatex)
        {
            AddPictures(entries, document.Resources);
        }

        _filesListed = null;
        _files.Show(entries, owned ? "Dentro del proyecto" : PlaceOf(_file), canAdd: owned || (_file is not null && IsLatex), owned);
    }

    /// <summary>
    /// Las imágenes de un documento suelto y lo que hay en su carpeta, que es de quien lo abre: puede tener miles de archivos o
    /// estar en la red. Se busca aparte, con lo demás de la lista ya a la vista.
    /// </summary>
    private async Task ListAsync(List<FileEntry> start, ResourceSet resources, ProjectFile? file, int turn)
    {
        List<FileEntry> entries = [.. start];
        await Task.Run(() =>
        {
            AddPictures(entries, resources);
            if (file is not null)
            {
                entries.Add(new FileEntry(FileKind.Folder, "En la misma carpeta", "\n\n", null, 0, 0, null));
                AddFolder(entries, file.Home, file.Home, 1, file.DocumentPath, latex: false, deep: false);
            }
        });
        if (turn == _filesTurn)
        {
            _files.Show(entries, PlaceOf(file), canAdd: false, owned: false);
            _filesListed = file?.Path;
        }
    }

    private static void AddPictures(List<FileEntry> entries, ResourceSet resources)
    {
        var inside = resources.Ids.Where(i => IsPicture(resources.Find(i)!)).Order(ByName).ToList();
        if (inside.Count > 0)
        {
            entries.Add(new FileEntry(FileKind.Folder, "Imágenes del documento", "\n", null, 0, 0, null));
            entries.AddRange(inside.Select((id, i) =>
            {
                var resource = resources.Find(id)!;
                return new FileEntry(FileKind.Image, NameOf(id, i + 1), string.Empty, null, resource.Bytes.Length, 1, () => resource.Bytes.ToArray()) { ContentType = resource.ContentType };
            }));
        }
    }

    private static string PlaceOf(ProjectFile? file) => file is null ? "Guarda el documento para añadirle archivos" : FileSheets.ShortFolder(file.Path);

    /// <summary>La última vez que se pidió la lista: lo que llegue de otra anterior ya no vale.</summary>
    private int _filesTurn;

    /// <summary>El documento suelto cuya carpeta se ve ya en la lista.</summary>
    private string? _filesListed;

    /// <summary>Lo que se ve en la página: una imagen o, en un documento sacado de un PDF, un trozo suyo.</summary>
    private static bool IsPicture(Resource resource) => resource.ContentType.StartsWith("image/", StringComparison.Ordinal) || resource.ContentType == "application/pdf";

    /// <summary>Una imagen puesta o sacada de un PDF no tiene nombre: se numera.</summary>
    private static string NameOf(string id, int number) => id.StartsWith("new/", StringComparison.Ordinal) ? $"Imagen {number}" : Path.GetFileName(id);

    private static void AddFolder(List<FileEntry> entries, string home, string folder, int depth, string main, bool latex, bool deep = true)
    {
        try
        {
            if (deep && depth < 4)
            {
                foreach (var inner in new DirectoryInfo(folder).EnumerateDirectories().Where(d => !d.Name.StartsWith('.')).OrderBy(d => d.Name, ByName).Take(60))
                {
                    if (entries.Count >= MostFiles)
                    {
                        return;
                    }

                    var at = entries.Count;
                    entries.Add(new FileEntry(FileKind.Folder, inner.Name, Path.GetRelativePath(home, inner.FullName).Replace('\\', '/'), inner.FullName, 0, depth, null));
                    AddFolder(entries, home, inner.FullName, depth + 1, main, latex);
                    if (entries.Count == at + 1)
                    {
                        entries.RemoveAt(at); // Sin nada que enseñar.
                    }
                }
            }

            foreach (var item in new DirectoryInfo(folder).EnumerateFiles().OrderBy(f => f.Name, ByName))
            {
                if (entries.Count >= MostFiles)
                {
                    return;
                }

                if (FileEntry.KindOf(item.Name, latex) is { } kind && !string.Equals(item.FullName, main, StringComparison.OrdinalIgnoreCase) && (deep || kind is FileKind.Document or FileKind.Image))
                {
                    entries.Add(new FileEntry(kind, item.Name, Path.GetRelativePath(home, item.FullName).Replace('\\', '/'), item.FullName, item.Length, depth, () => File.ReadAllBytes(item.FullName)) { Written = item.LastWriteTimeUtc });
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Una carpeta que no se deja leer se queda sin enseñar.
        }
    }

    private async void PickFiles()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Añadir archivos", AllowMultiple = true });
        AddFiles([.. files.Select(f => f.TryGetLocalPath()).OfType<string>()]);
    }

    internal void AddFiles(IReadOnlyList<string> paths)
    {
        if (paths.Count > 0)
        {
            ChangeFiles(file =>
            {
                foreach (var path in paths)
                {
                    file.AddFile(path);
                }
            }, paths.Count == 1 ? $"Se añadió {Path.GetFileName(paths[0])}." : $"Se añadieron {paths.Count} archivos.");
        }
    }

    /// <returns>Falso si no se pudo; ya se dijo por qué.</returns>
    private bool ChangeFiles(Action<ProjectFile> change, string done)
    {
        if (_file is not { } file)
        {
            return false;
        }

        var changed = false;

        try
        {
            change(file);
            changed = true;
            RereadFiles();
            Status.Text = done;
            CheckSoon(); // Puede ser la imagen o la bibliografía que faltaba.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status.Text = $"No se pudo: {FileErrors.Explain(exception, file.Path)}";
        }

        SyncFiles();
        return changed;
    }

    /// <summary>En LaTeX los archivos de al lado son parte del documento: se vuelve a leer con ellos.</summary>
    private void RereadFiles()
    {
        if (IsLatex)
        {
            _codePending = true;
            AgeTexPdf();
            ReadCode();
        }
    }

    internal async void OpenEntry(FileEntry entry)
    {
        if (entry.Kind != FileKind.Document && !CloseSideFile())
        {
            return;
        }

        switch (entry.Kind)
        {
            case FileKind.Image when entry.IsPdf && entry.Path is { } path:
                ChooseSide(path); // Un PDF es para leerlo entero, no para ver su primera hoja como una imagen.
                break;
            case FileKind.Document when entry.Path is { } path:
                _ = OpenFileAsync(path);
                break;
            case FileKind.Text when entry.Path is { } path:
                try
                {
                    var text = await File.ReadAllTextAsync(path);
                    var editor = new CodeEditor { LetterSize = _code.LetterSize, LetterFamily = CodeLetter };
                    editor.Show(text, fresh: true);
                    editor.Written += (_, _) => SaveFileButton.IsEnabled = true;
                    _sideText = (entry, editor, text);
                    ShowSideFile(entry, editor, entry.SizeText);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Status.Text = $"No se pudo abrir {entry.Name}: {FileErrors.ExplainOpening(exception)}";
                }

                break;
            case FileKind.Image:
                if (await Task.Run(() => entry.Draw(4000)) is { } drawn)
                {
                    var image = new Image { Source = drawn.Picture, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Avalonia.Thickness(24) };
                    RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
                    ShowSideFile(entry, new Border { Classes = { "picture" }, Margin = new Avalonia.Thickness(10), Child = image }, $"{drawn.Size.Width} × {drawn.Size.Height}, {entry.SizeText}");
                }
                else
                {
                    Status.Text = $"No se pudo dibujar {entry.Name}.";
                }

                break;
        }
    }

    private void ShowSideFile(FileEntry entry, Control view, string detail)
    {
        FileViewName.Text = entry.Name;
        FileViewDetail.Text = detail;
        SaveFileButton.IsVisible = _sideText is not null;
        SaveFileButton.IsEnabled = false;
        FileViewHost.Child = view;
        FilePane.IsVisible = true;
        CloseFileButton.Focus();
    }

    /// <summary>Cierra el archivo abierto sobre el documento; lo cambiado en él se guarda. Si no se puede, sigue abierto y devuelve falso.</summary>
    private bool CloseSideFile()
    {
        if (!FilePane.IsVisible)
        {
            return true;
        }

        if (!SaveSideFile())
        {
            return false;
        }

        _sideText = null;
        FilePane.IsVisible = false;
        FileViewHost.Child = null;
        FocusText();
        return true;
    }

    /// <returns>Falso si había algo que guardar y no se pudo.</returns>
    private bool SaveSideFile()
    {
        if (_sideText is not { } open || open.Editor.Text == open.Text)
        {
            return true;
        }

        var text = open.Editor.Text;
        if (!ChangeFiles(file => file.WriteFile(open.Entry.Relative, text), $"Se guardó {open.Entry.Name}."))
        {
            return false;
        }

        _sideText = open with { Text = text };
        SaveFileButton.IsEnabled = false;
        return true;
    }

    /// <summary>Pone una imagen donde está el cursor: en la página o, en LaTeX, como una figura con su código.</summary>
    internal void InsertEntry(FileEntry entry)
    {
        CloseSideFile();
        if (!IsLatex)
        {
            // Lo que no trae su formato en el nombre, como el trozo de un PDF, entra como una imagen corriente.
            var (bytes, name) = (entry.Load?.Invoke(), entry.Name);
            if (bytes is not null && entry.ContentType == "application/pdf" && Path.HasExtension(name))
            {
                _ = InsertPdfPages(bytes, name); // Un PDF entero: se eligen sus páginas.
                return;
            }

            if (bytes is not null && !Path.HasExtension(name))
            {
                (bytes, name) = (entry.ContentType is "image/png" ? bytes : Pictures.ToPng(new Resource(entry.ContentType, bytes)), name + ".png");
            }

            if (bytes is null || !Pages.InsertImage(bytes, name))
            {
                Status.Text = $"No se pudo leer la imagen {entry.Name}.";
            }

            return;
        }

        if (LatexPicture(entry) is not { } picture)
        {
            Status.Text = $"No se pudo leer la imagen {entry.Name}.";
            return;
        }

        _code.InsertBlock($"\\begin{{figure}}[ht]\n  \\centering\n  \\includegraphics[width=0.7\\linewidth]{{{picture}}}\n  \\caption{{|}}\n\\end{{figure}}");
        if (!UsesPackage("graphicx"))
        {
            AddPackage("graphicx");
        }
    }

    /// <summary>La ruta de una imagen para el código: la suya o, si LaTeX no entiende su formato, la de una copia en PNG a su lado.</summary>
    private string? LatexPicture(FileEntry entry)
    {
        if (entry.ContentType is "image/png" or "image/jpeg" or "application/pdf")
        {
            return entry.Relative;
        }

        string? copy = null;
        if (entry.Load?.Invoke() is { } bytes && Pictures.ToPng(new Resource(entry.ContentType, bytes)) is { } png)
        {
            var name = Path.GetFileNameWithoutExtension(entry.Name) + ".png";
            ChangeFiles(file => copy = file.AddFile(name, png), $"LaTeX no admite {Path.GetExtension(entry.Name)}: se añadió una copia, {name}.");
        }

        return copy;
    }
}
