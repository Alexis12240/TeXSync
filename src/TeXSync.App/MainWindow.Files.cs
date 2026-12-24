using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Threading;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Archivo: documentos recientes, autoguardado en el mismo archivo, copias de recuperación por si el programa se cierra
/// sin guardar, y la pregunta de guardar los cambios al cerrar.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly string SettingsFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TeXSync");
    private static readonly string RecentFile = Path.Combine(SettingsFolder, "recientes.txt");

    /// <summary>Las copias de recuperación: no se sincronizan con el perfil, como las de Word.</summary>
    private static readonly string RecoveryFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "Recuperación");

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

    private bool Edited => Pages.Document is not null && !ReferenceEquals(Pages.Document, _saved);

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

    /// <summary>
    /// Abre un archivo del disco: si ya está abierto, va a su ventana; si esta ventana tiene un documento en blanco sin
    /// tocar, en esta; si no, en otra, para no perder lo que hay en esta.
    /// </summary>
    public void OpenFile(string path)
    {
        var windows = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<MainWindow>() ?? [this];
        if (windows.FirstOrDefault(w => w._path is { } open && string.Equals(Path.GetFullPath(open), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) is { } already)
        {
            already.Activate();
            return;
        }

        Document document;
        ProjectFile? file = null;
        try
        {
            file = DocumentFile.IsReadOnly(path) ? null : ProjectFile.Open(path);
            document = file?.Load() ?? DocumentFile.Load(path);
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            file?.Dispose();
            Status.Text = $"No se pudo abrir {Path.GetFileName(path)}: {FileErrors.ExplainOpening(exception)}";
            return;
        }

        var window = Pages.Document is null || (_path is null && !Edited) ? this : OpenWindow();
        window.Show(document, path, file: file);
    }

    // Autoguardado.

    private void ScheduleAutoSave()
    {
        _autoSave.Stop();
        if (Settings.AutoSave && (_path is not null || _isBlank) && Edited)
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
        if (!Edited || Pages.Document is not { } document)
        {
            DeleteRecovery();
            return;
        }

        // Sin nombre no es un documento abierto por nadie: es el de una prueba automática.
        if (_name.Length == 0 || ReferenceEquals(document, _recovered))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(RecoveryFolder);
            _recoveryLock ??= new FileStream(Path.Combine(RecoveryFolder, _recoveryId + ".lock"), FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            var name = Path.GetExtension(_name).Length > 0 ? _name : _name + DocumentFile.ExtensionFor(DocumentFile.FormatOf(_name, document), document);
            var native = ProjectFile.IsProject(name) ? Path.ChangeExtension(name, DocumentFile.ExtensionFor(DocumentFile.FormatOf(name, document), document)) : name;
            var target = Path.Combine(RecoveryFolder, _recoveryId + Path.GetExtension(native));
            using (var stream = File.Create(target + ".tmp"))
            {
                DocumentFile.Save(document, stream, native);
            }

            File.Move(target + ".tmp", target, overwrite: true);
            File.WriteAllText(Path.Combine(RecoveryFolder, _recoveryId + ".origen"), (_path ?? string.Empty) + "\n" + name);
            _recovered = document;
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

            var copy = Directory.EnumerateFiles(RecoveryFolder, id + ".*").FirstOrDefault(f => DocumentFile.Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
            try
            {
                if (copy is not null && File.ReadAllText(origin).Split('\n') is [var path, var name, ..])
                {
                    var original = path.Length > 0 ? path : null;
                    var file = original is not null && File.Exists(original) ? ProjectFile.Open(original) : null;
                    var document = DocumentFile.Load(File.ReadAllBytes(copy), Path.ChangeExtension(name, Path.GetExtension(copy)), Path.GetDirectoryName(file?.DocumentPath ?? original));
                    var window = Pages.Document is null || (_path is null && !Edited) ? this : OpenWindow();
                    window.Show(document, original, name, file);
                    window._saved = null;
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
        if (_closing || !Edited)
        {
            return;
        }

        e.Cancel = true;

        // Con el autoguardado puesto y un archivo donde guardar no hay nada que preguntar, salvo que no se pueda.
        if (Settings.AutoSave && _path is not null && await SaveAsync())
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
        }
    }

    /// <summary>¿Guardar los cambios? Verdadero: guardar; falso: no guardar; <c>null</c>: seguir con el documento.</summary>
    private async Task<bool?> AskToSaveAsync()
    {
        var dialog = new Window
        {
            Title = "TeXSync",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        bool? answer = null;
        Button Choice(string text, bool? value, bool isDefault = false, bool isCancel = false)
        {
            var button = new Button { Content = text, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = isDefault, IsCancel = isCancel };
            button.Click += (_, _) =>
            {
                answer = value;
                dialog.Close();
            };
            return button;
        }

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = $"¿Quieres guardar los cambios en {_name}?", FontSize = 15, MaxWidth = 380, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new TextBlock { Text = "Si no los guardas, se perderán.", Opacity = 0.7 },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 8, 0, 0),
                    Children = { Choice("Guardar", true, isDefault: true), Choice("No guardar", false), Choice("Cancelar", null, isCancel: true) },
                },
            },
        };
        await dialog.ShowDialog(this);
        return answer;
    }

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
