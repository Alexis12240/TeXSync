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
    private static readonly string AutoSaveFile = Path.Combine(SettingsFolder, "autoguardado.txt");

    /// <summary>Las copias de recuperación: no se sincronizan con el perfil, como las de Word.</summary>
    private static readonly string RecoveryFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "Recuperación");

    private const int MaxRecent = 15;

    /// <summary>Autoguardado: unos segundos después del último cambio, para no guardar con cada letra.</summary>
    private readonly DispatcherTimer _autoSave = new() { Interval = TimeSpan.FromSeconds(3) };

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
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) => FillRecent(menu);
        RecentButton.Flyout = menu;

        AutoSaveButton.IsChecked = ReadSetting(AutoSaveFile) == "1";
        AutoSaveButton.Click += (_, _) =>
        {
            WriteSetting(AutoSaveFile, AutoSaveButton.IsChecked == true ? "1" : "0");
            ScheduleAutoSave();
            if (AutoSaveButton.IsChecked == true && _path is null && Pages.Document is not null)
            {
                Status.Text = "El autoguardado empieza cuando el documento tenga un archivo: guárdalo una vez (Ctrl+S).";
            }
        };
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

    private void FillRecent(MenuFlyout menu)
    {
        menu.Items.Clear();
        var paths = RecentPaths();
        if (paths.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "No hay documentos recientes", IsEnabled = false });
            return;
        }

        foreach (var path in paths)
        {
            var exists = File.Exists(path);
            var item = new MenuItem
            {
                Header = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = Path.GetFileName(path), FontWeight = Avalonia.Media.FontWeight.SemiBold },
                        new TextBlock { Text = exists ? Path.GetDirectoryName(path) : "Ya no está en " + Path.GetDirectoryName(path), FontSize = 11, Opacity = 0.65 },
                    },
                },
                Opacity = exists ? 1 : 0.6,
            };
            ToolTip.SetTip(item, path);
            item.Click += (_, _) =>
            {
                if (File.Exists(path))
                {
                    OpenFile(path);
                }
                else
                {
                    Forget(path);
                    Status.Text = $"Ya no existe: {path}. Se quitó de los recientes.";
                }
            };
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "Borrar la lista" };
        clear.Click += (_, _) => WriteSetting(RecentFile, string.Empty);
        menu.Items.Add(clear);
    }

    /// <summary>
    /// Abre un archivo del disco: si ya está abierto, va a su ventana; si esta ventana tiene un documento en blanco sin
    /// tocar, en esta; si no, en otra, para no perder lo que hay en esta.
    /// </summary>
    private void OpenFile(string path)
    {
        var windows = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<MainWindow>() ?? [this];
        if (windows.FirstOrDefault(w => w._path is { } open && string.Equals(Path.GetFullPath(open), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) is { } already)
        {
            already.Activate();
            return;
        }

        Document document;
        try
        {
            document = DocumentFile.Load(path);
        }
        catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or IOException or UnauthorizedAccessException)
        {
            Status.Text = $"No se pudo abrir: {exception.Message}";
            return;
        }

        var window = Pages.Document is null || (_path is null && !Edited) ? this : OpenWindow();
        window.Show(document, path);
    }

    // Autoguardado.

    private void ScheduleAutoSave()
    {
        _autoSave.Stop();
        if (AutoSaveButton.IsChecked == true && _path is not null && Edited)
        {
            _autoSave.Start();
        }
    }

    private void AutoSave()
    {
        if (AutoSaveButton.IsChecked != true || _path is null || !Edited || Pages.Document is not { } document)
        {
            return;
        }

        try
        {
            var warnings = DocumentFile.Save(document, _path);
            MarkSaved(document, warnings);
            Status.Text = warnings.IsEmpty ? $"Guardado automáticamente: {_name}" : SavedText(_name, warnings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status.Text = $"El autoguardado no pudo guardar: {exception.Message}";
        }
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

        if (ReferenceEquals(document, _recovered))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(RecoveryFolder);
            _recoveryLock ??= new FileStream(Path.Combine(RecoveryFolder, _recoveryId + ".lock"), FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            var name = Path.GetExtension(_name).Length > 0 ? _name : _name + DocumentFile.Word;
            var target = Path.Combine(RecoveryFolder, _recoveryId + DocumentFile.FormatOf(name));
            using (var stream = File.Create(target + ".tmp"))
            {
                DocumentFile.Save(document, stream, name);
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

            var copy = Directory.EnumerateFiles(RecoveryFolder, id + ".*").FirstOrDefault(f => f.EndsWith(DocumentFile.Word, StringComparison.OrdinalIgnoreCase) || f.EndsWith(DocumentFile.Latex, StringComparison.OrdinalIgnoreCase));
            try
            {
                if (copy is not null && File.ReadAllText(origin).Split('\n') is [var path, var name, ..])
                {
                    var original = path.Length > 0 ? path : null;
                    var document = DocumentFile.Load(File.ReadAllBytes(copy), name, Path.GetDirectoryName(original));
                    var window = Pages.Document is null || (_path is null && !Edited) ? this : OpenWindow();
                    window.Show(document, original, name);
                    window._saved = null;
                    window.ShowStatus();
                    window.WriteRecovery();
                    window.Status.Text = $"Recuperado: {name}. Tenía cambios sin guardar cuando TeXSync se cerró; guárdalo para conservarlos.";
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or System.Xml.XmlException or IOException or UnauthorizedAccessException)
            {
                Status.Text = $"No se pudo recuperar un documento: {exception.Message}";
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
        if (_closing || !Edited)
        {
            return;
        }

        e.Cancel = true;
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
