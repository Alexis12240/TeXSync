using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Archivo: documentos recientes, autoguardado en el mismo archivo, copias de recuperación por si el programa se cierra
/// sin guardar, y la pregunta de guardar los cambios al cerrar.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Lo reciente. Las pruebas usan otra, para no tocar la del usuario.</summary>
    internal static string SettingsFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TeXSync");

    private static string RecentFile => Path.Combine(SettingsFolder, "recientes.txt");

    /// <summary>Las copias de recuperación: no se sincronizan con el perfil, como las de Word. Las pruebas usan otra carpeta.</summary>
    internal static string RecoveryFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "Recuperación");

    private const int MaxRecent = 15;

    /// <summary>Autoguardado: un momento después del último cambio, para no guardar con cada letra.</summary>
    private readonly DispatcherTimer _autoSave = new() { Interval = TimeSpan.FromSeconds(1.5) };

    /// <summary>El autoguardado que está escribiendo el archivo: nadie más lo toca hasta que acabe.</summary>
    private Task? _saving;

    /// <summary>Copia de recuperación cada dos minutos si hay cambios sin guardar.</summary>
    private readonly DispatcherTimer _recovery = new() { Interval = TimeSpan.FromMinutes(2) };

    private readonly string _recoveryId = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Abierto mientras la ventana vive: otra instancia de TeXSync no puede borrarlo, así que sus copias no se toman por
    /// las de un cierre inesperado.
    /// </summary>
    private FileStream? _recoveryLock;

    /// <summary>El documento de la última copia de recuperación, para no escribirla otra vez si no cambió.</summary>
    private Document? _recovered;

    /// <summary>Ya se respondió a la pregunta de guardar: el siguiente cierre no pregunta.</summary>
    private bool _closing;

    private bool Edited => _pdf is not null ? _pdf.IsEdited : Pages.Document is not null && !ReferenceEquals(Pages.Document, _saved);

    private void BuildFileControls()
    {
        AutoSaveButton.IsChecked = Settings.AutoSave;
        AutoSaveButton.IsCheckedChanged += (_, _) => Settings.AutoSave = AutoSaveButton.IsChecked == true;
        _autoSave.Tick += (_, _) =>
        {
            _autoSave.Stop();
            AutoSave();
        };
        _recovery.Tick += (_, _) => WriteRecovery();
        _recovery.Start();
        Pages.DocumentChanged += (_, _) => ScheduleAutoSave();
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _autoSave.Stop();
            _recovery.Stop();
            DeleteRecovery();
            _file?.Dispose();
            _pdf?.Dispose();
            _references.ForEach(r => r.Pdf?.Dispose());
            CloseTexPdf();
        };
    }

    // Documentos recientes.

    /// <summary>Los últimos documentos abiertos o guardados, del más reciente al más antiguo.</summary>
    private static List<string> RecentPaths() =>
        ReadSetting(RecentFile) is { } text ? [.. text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)] : [];

    /// <summary>Pone el archivo el primero de los recientes.</summary>
    private static void Remember(string path)
    {
        var full = Path.GetFullPath(path);
        var list = RecentPaths();
        list.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, full);
        WriteSetting(RecentFile, string.Join('\n', list.Take(MaxRecent)));
    }

    private static void Forget(string path)
    {
        var list = RecentPaths();
        list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        WriteSetting(RecentFile, string.Join('\n', list));
    }

    private IEnumerable<MainWindow> OpenWindows() => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<MainWindow>() ?? [this];

    private static bool SamePath(string one, string other) => string.Equals(Path.GetFullPath(one), Path.GetFullPath(other), StringComparison.OrdinalIgnoreCase);

    /// <summary>La ventana para otro documento: esta si no tiene nada que perder o, si no, una nueva.</summary>
    private MainWindow FreeWindow() => !HasContent || (_path is null && !Edited) ? this : OpenWindow();

    /// <summary>
    /// Abre un archivo del disco: si ya está abierto, va a su ventana; si esta ventana tiene un documento en blanco sin
    /// tocar, en esta; si no, en otra, para no perder lo que hay en esta. Devuelve la ventana donde quedó; <c>null</c> si no se pudo.
    /// </summary>
    public MainWindow? OpenFile(string path)
    {
        if (GoToOpen(path) is { } already)
        {
            return already;
        }

        try
        {
            return Place(Read(path), path);
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            SayNotOpened(path, exception);
            return null;
        }
    }

    /// <summary>
    /// Como <see cref="OpenFile"/>, pero se lee y se maqueta aparte: la ventana sigue moviéndose. Desde el inicio, si tarda, la
    /// curva baja y dice qué se está abriendo.
    /// </summary>
    internal Task<MainWindow?> OpenFileAsync(string path) => OpenFileAsync(path, null);

    /// <param name="reading">Lo que ya se está leyendo de él, si se empezó antes.</param>
    private async Task<MainWindow?> OpenFileAsync(string path, Task<Contents>? reading)
    {
        if (_opening)
        {
            return null; // Un doble clic de más.
        }

        if (GoToOpen(path) is { } already)
        {
            return already;
        }

        _opening = true;
        try
        {
            FrameLog.Moment("se pide un documento");
            reading ??= Task.Run(() => Read(path));
            if (Home.IsVisible && !HasContent)
            {
                await Home.CoverAsync(Path.GetFileName(path), reading);
            }
            else
            {
                Status.Text = $"Abriendo {Path.GetFileName(path)}...";
            }

            var contents = await reading;
            FrameLog.Moment("documento leído y maquetado");
            var window = Place(contents, path);
            FrameLog.Moment("documento puesto en la ventana");
            return window;
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            Home.Uncover();
            SayNotOpened(path, exception);
            return null;
        }
        finally
        {
            _opening = false;
        }
    }

    private bool _opening;

    /// <summary>
    /// El archivo con el que se abrió la app: se empieza a leer ya y la ventana sale enseguida, con su nombre sobre la curva.
    /// Si no se puede abrir, queda el inicio con el motivo.
    /// </summary>
    private void OpenAtStart(string path, Task<Contents>? reading)
    {
        if (Home.IsVisible)
        {
            Home.Cover(Path.GetFileName(path), Height);
        }

        _ = OpenFileAsync(path, reading);
    }

    /// <summary>Lo leído de un archivo. De un PDF, solo sus bytes: su vista es un control.</summary>
    private readonly record struct Contents(ReadyDocument? Document, ProjectFile? File, byte[]? Pdf);

    /// <summary>Lee un archivo y lo maqueta. No necesita el hilo de la interfaz.</summary>
    private static Contents Read(string path)
    {
        if (DocumentFile.IsPdf(path))
        {
            return new Contents(null, null, File.ReadAllBytes(path));
        }

        var file = DocumentFile.IsTemplate(path) ? null : ProjectFile.Open(path);
        try
        {
            var ready = new ReadyDocument(file?.Load() ?? DocumentFile.Load(path));
            ready.ReadFirstPictures();
            return new Contents(ready, file, null);
        }
        catch
        {
            file?.Dispose();
            throw;
        }
    }

    /// <summary>Enseña lo leído en la ventana que toque.</summary>
    private MainWindow Place(Contents contents, string path)
    {
        if (contents.Pdf is { } bytes)
        {
            var pdf = ReadPdf(bytes);
            var reader = FreeWindow();
            reader.ShowPdf(pdf, path, Path.GetFileName(path));
            return reader;
        }

        var window = FreeWindow();
        window.Show(contents.Document!, path, file: contents.File);
        return window;
    }

    /// <summary>Si ese archivo ya está abierto, va a su ventana.</summary>
    private MainWindow? GoToOpen(string path)
    {
        var already = OpenWindows().FirstOrDefault(w => w._path is { } open && SamePath(open, path));
        already?.Activate();
        return already;
    }

    private void SayNotOpened(string path, Exception exception) =>
        Status.Text = $"No se pudo abrir {Path.GetFileName(path)}: {FileErrors.ExplainOpening(exception)}";

    // Autoguardado.

    private void ScheduleAutoSave()
    {
        _autoSave.Stop();
        if (_pdf is null && Settings.AutoSave && (_path is not null || _isBlank) && Edited)
        {
            _autoSave.Start();
        }
    }

    /// <summary>Guarda aparte, sin parar a quien escribe. Lo escrito mientras tanto se guarda en la siguiente.</summary>
    private async void AutoSave()
    {
        FlushCode();
        if (!Settings.AutoSave || !Edited || Pages.Document is not { } document)
        {
            return;
        }

        if (_file is null && _isBlank)
        {
            NameBlank();
        }

        if (_file is not { } file)
        {
            return;
        }

        if (_saving is { IsCompleted: false })
        {
            _autoSave.Start();
            return;
        }

        try
        {
            var comments = _comments;
            var save = Task.Run(() => file.Save(document, comments, Author, automatic: true));
            _saving = save;
            SyncTitleBar();
            var warnings = await save;
            _saving = null;
            if (_file == file)
            {
                SyncSidePanel();
                MarkSaved(document, warnings);
                Status.Text = warnings.IsEmpty ? Status.Text : SavedText(_name, warnings);
                ScheduleAutoSave();
            }
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            _saving = null;
            SyncTitleBar();
            Status.Text = $"No se pudo guardar solo: {FileErrors.Explain(exception, file.Path)}";
        }
    }

    /// <summary>
    /// Un documento en blanco se vuelve proyecto en cuanto se escribe en él, sin preguntar nada: se guarda en la carpeta de los
    /// proyectos con el nombre que tiene, y se le cambia cuando se quiera.
    /// </summary>
    private void NameBlank()
    {
        var name = Path.GetFileNameWithoutExtension(_name);
        var path = Path.Combine(NewProject.Folder, name + ProjectFile.Extension);
        for (var i = 2; File.Exists(path); i++)
        {
            path = Path.Combine(NewProject.Folder, $"{name} ({i}){ProjectFile.Extension}");
        }

        try
        {
            Directory.CreateDirectory(NewProject.Folder);
            Attach(ProjectFile.New(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _isBlank = false; // No se insiste: queda sin guardar, y se dice.
            Status.Text = $"No se pudo guardar solo: {FileErrors.Explain(exception, path)}";
        }
    }

    /// <summary>El archivo de esta ventana pasa a ser otro.</summary>
    private void Attach(ProjectFile file)
    {
        if (!ReferenceEquals(_file, file))
        {
            _file?.Dispose();
        }

        _file = file;
        (_path, _name) = (file.Path, Path.GetFileName(file.Path));
        _isBlank = false;
        Remember(file.Path);
    }

    // Recuperación.

    /// <summary>Escribe la copia de recuperación si hay cambios sin guardar; si no hay, la borra.</summary>
    private void WriteRecovery()
    {
        if (!Edited)
        {
            DeleteRecovery();
            return;
        }

        if (_pdf is { } pdf)
        {
            WriteRecovery(_name, target => File.WriteAllBytes(target, pdf.Save()));
            return;
        }

        if (Pages.Document is not { } document)
        {
            return;
        }

        // Sin nombre no es un documento abierto por nadie: es el de una prueba automática.
        if (_name.Length == 0 || ReferenceEquals(document, _recovered))
        {
            return;
        }

        var name = Path.GetExtension(_name).Length > 0 ? _name : _name + DocumentFile.ExtensionFor(DocumentFile.FormatOf(_name, document), document);
        var native = ProjectFile.IsProject(name) ? Path.ChangeExtension(name, DocumentFile.ExtensionFor(DocumentFile.FormatOf(name, document), document)) : name;
        WriteRecovery(name, target =>
        {
            using var stream = File.Create(target);
            DocumentFile.Save(document, stream, native);
        }, Path.GetExtension(native));
        _recovered = document;
    }

    /// <param name="write">Escribe la copia en la ruta que se le da.</param>
    /// <param name="extension">La de la copia, si no es la de su nombre.</param>
    private void WriteRecovery(string name, Action<string> write, string? extension = null)
    {
        try
        {
            Directory.CreateDirectory(RecoveryFolder);
            _recoveryLock ??= new FileStream(Path.Combine(RecoveryFolder, _recoveryId + ".lock"), FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            var target = Path.Combine(RecoveryFolder, _recoveryId + (extension ?? Path.GetExtension(name)));
            write(target + ".tmp");
            File.Move(target + ".tmp", target, overwrite: true);
            File.WriteAllText(Path.Combine(RecoveryFolder, _recoveryId + ".origen"), (_path ?? string.Empty) + "\n" + name);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Sin copia de recuperación se sigue trabajando; se intentará en la siguiente.
        }
    }

    private void DeleteRecovery()
    {
        _recovered = null;
        if (_recoveryLock is null)
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(RecoveryFolder, _recoveryId + ".*"))
        {
            if (!file.EndsWith(".lock", StringComparison.Ordinal))
            {
                TryDelete(file);
            }
        }

        _recoveryLock.Dispose();
        _recoveryLock = null;
    }

    /// <summary>
    /// Abre los documentos que quedaron sin guardar cuando TeXSync se cerró de golpe: cada uno en su ventana, con sus
    /// cambios pendientes y su archivo de antes, para guardarlo con Ctrl+S.
    /// </summary>
    public void RecoverDocuments()
    {
        if (!Directory.Exists(RecoveryFolder))
        {
            return;
        }

        foreach (var origin in Directory.EnumerateFiles(RecoveryFolder, "*.origen").ToList())
        {
            var id = Path.GetFileNameWithoutExtension(origin);
            var lockFile = Path.Combine(RecoveryFolder, id + ".lock");
            if (File.Exists(lockFile) && !TryDelete(lockFile))
            {
                continue; // Es de otra ventana de TeXSync que sigue abierta.
            }

            var copy = Directory.EnumerateFiles(RecoveryFolder, id + ".*").FirstOrDefault(f => DocumentFile.Extensions.Append(DocumentFile.Pdf).Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
            try
            {
                if (copy is not null && File.ReadAllText(origin).Split('\n') is [var path, var name, ..])
                {
                    var original = path.Length > 0 ? path : null;
                    var window = FreeWindow();
                    if (DocumentFile.IsPdf(copy))
                    {
                        window.ShowPdf(ReadPdf(File.ReadAllBytes(copy)), original, name);
                        window._pdf!.MarkEdited();
                    }
                    else
                    {
                        var file = original is not null && File.Exists(original) ? ProjectFile.Open(original) : null;
                        var document = DocumentFile.Load(File.ReadAllBytes(copy), Path.ChangeExtension(name, Path.GetExtension(copy)), Path.GetDirectoryName(file?.DocumentPath ?? original));
                        window.Show(document, original, name, file);
                        window._saved = null;
                    }

                    window.ShowStatus();
                    window.WriteRecovery();
                    window.Status.Text = $"Recuperado: {name}. Tenía cambios sin guardar cuando TeXSync se cerró; guárdalo para conservarlos.";
                }
            }
            catch (Exception exception) when (FileErrors.IsOpening(exception))
            {
                Status.Text = $"No se pudo recuperar un documento: {FileErrors.ExplainOpening(exception)}";
            }

            foreach (var file in Directory.EnumerateFiles(RecoveryFolder, id + ".*").ToList())
            {
                TryDelete(file);
            }
        }
    }

    // Al cerrar.

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        FlushCode();
        if (_closing)
        {
            return;
        }

        if (!Edited)
        {
            // Guardado solo, pero sin volver a crear aún el PDF del que salió. Si no se puede, se dice y el siguiente cierre no insiste.
            if (_remakes is { } remakes && Pages.Document is { } document && !ReferenceEquals(remakes.Written, document))
            {
                e.Cancel = _closing = true;
                await RemakePdfAsync(document);
                if (ReferenceEquals(_remakes?.Written, document))
                {
                    Close();
                }
            }

            return;
        }

        e.Cancel = true;

        // Con el autoguardado puesto y un archivo donde guardar no hay nada que preguntar, salvo que no se pueda. Un PDF no se guarda solo.
        if (_pdf is null && Settings.AutoSave && _path is not null && await SaveAsync())
        {
            _closing = true;
            Close();
            return;
        }

        switch (await AskToSaveAsync())
        {
            case true when await SaveAsync():
            case false:
                _closing = true;
                Close();
                break;
            default:
                Updater.CancelRestart();
                break;
        }
    }

    /// <summary>¿Guardar los cambios? Verdadero: guardar; falso: no guardar; <c>null</c>: seguir con el documento.</summary>
    private Task<bool?> AskToSaveAsync() => Prompt.ChooseAsync(this, $"¿Quieres guardar los cambios en {_name}?", "Si no los guardas, se perderán.", [("Guardar", true), ("No guardar", false)]);

    // Preferencias.

    private static string? ReadSetting(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteSetting(string file, string value)
    {
        try
        {
            Directory.CreateDirectory(SettingsFolder);
            File.WriteAllText(file, value);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Sin poder guardar la preferencia se sigue igual; solo no se recordará.
        }
    }

    private static bool TryDelete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
