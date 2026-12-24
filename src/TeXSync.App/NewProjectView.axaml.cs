using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Proyecto nuevo: el formato, el nombre y la plantilla, con su primera página al lado, y dónde se guardará. Crea el
/// archivo en esa carpeta; nunca escribe sobre uno que ya existe.
/// </summary>
public sealed partial class NewProjectView : UserControl
{
    private string _format = DocumentFile.Word;
    private Template _template = Templates.For(DocumentFile.Word)[0];

    /// <summary>La plantilla y el título de la vista previa que se pidió la última: si llega otra antes, no se enseña.</summary>
    private (Template Template, string Title) _asked;

    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public NewProjectView()
    {
        InitializeComponent();
        foreach (var (format, name) in new[] { (DocumentFile.Word, "Documento"), (DocumentFile.Latex, "LaTeX"), (DocumentFile.PowerPoint, "Presentación") })
        {
            Formats.Children.Add(Chip("formato", name, format, () => ChooseFormat(format)));
        }

        NameBox.TextChanged += (_, _) =>
        {
            ShowPlace();
            _typing.Stop();
            _typing.Start();
        };
        _typing.Tick += (_, _) =>
        {
            _typing.Stop();
            ShowPreview();
        };
        FolderButton.Click += async (_, _) => await ChooseFolderAsync();
        KindButton.Click += (_, _) =>
        {
            _project = !_project;
            ShowPlace();
        };
        CancelButton.Click += (_, _) => Closed?.Invoke();
        CreateButton.Click += (_, _) => Create();
        Veil.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, Veil))
            {
                Closed?.Invoke();
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Closed?.Invoke();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && e.Source is TextBox)
            {
                Create();
                e.Handled = true;
            }
        };
        SizeChanged += (_, e) => Side.IsVisible = e.NewSize.Width >= 720;
    }

    /// <summary>Dónde se guardan los proyectos: la última carpeta elegida o, si no, Documentos, TeXSync.</summary>
    internal string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify), "TeXSync");

    /// <summary>Se eligió otra carpeta: para recordarla.</summary>
    internal Action<string>? FolderChosen { get; set; }

    /// <summary>Se creó el archivo de esta ruta.</summary>
    internal Action<string>? Created { get; set; }

    /// <summary>Se cierra sin crear nada.</summary>
    internal Action? Closed { get; set; }

    private string ProjectName => NameBox.Text?.Trim() ?? string.Empty;

    /// <summary>Se crea un proyecto; si no, solo el archivo de su formato.</summary>
    private bool _project = true;

    private string Kind => _project ? ProjectFile.Extension : _format;

    private string Target => Path.Combine(Folder, ProjectName + Kind);

    /// <summary>Empieza de nuevo, con un nombre libre ya puesto y elegido para escribir encima.</summary>
    internal void Start()
    {
        _project = true;
        ChooseFormat(DocumentFile.Word);
        NameBox.Text = FreeName();
        ShowPreview();
        Dispatcher.UIThread.Post(() =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        });
    }

    private string FreeName()
    {
        for (var i = 1; ; i++)
        {
            var name = i == 1 ? "Proyecto nuevo" : $"Proyecto nuevo {i}";
            if (!DocumentFile.Extensions.Append(ProjectFile.Extension).Any(e => File.Exists(Path.Combine(Folder, name + e))))
            {
                return name;
            }
        }
    }

    private void ChooseFormat(string format)
    {
        _format = format;
        foreach (var chip in Formats.Children.OfType<RadioButton>())
        {
            chip.IsChecked = Equals(chip.Tag, format);
        }

        Choices.Children.Clear();
        foreach (var template in Templates.For(format))
        {
            Choices.Children.Add(Chip("plantilla", template.Name, template, () => ChooseTemplate(template)));
        }

        ChooseTemplate(Templates.For(format)[0]);
        ShowPlace();
    }

    private void ChooseTemplate(Template template)
    {
        _template = template;
        foreach (var chip in Choices.Children.OfType<RadioButton>())
        {
            chip.IsChecked = Equals(chip.Tag, template);
        }

        ShowPreview();
    }

    private static RadioButton Chip(string group, string name, object tag, Action choose)
    {
        var chip = new RadioButton { Classes = { "chip" }, GroupName = group, Content = name, Tag = tag };
        AutomationProperties.SetName(chip, name);
        chip.Click += (_, _) => choose();
        return chip;
    }

    private void ShowPlace()
    {
        FileSheets.Set(Sheet, SheetText, Kind);
        FileText.Text = ProjectName + Kind;
        KindText.Text = _project ? "Un solo archivo con texto, imágenes, referencias y versiones." : $"Solo el archivo {_format}. Sus versiones se quedan en este equipo.";
        KindButton.Content = _project ? $"Guardar solo como {_format}" : "Guardar como proyecto .tsync";
        PlaceText.Text = $"Se guardará en {FileSheets.ShortFolder(Target)}";
        ToolTip.SetTip(PlaceText, Folder);
        var problem = ProblemWithName();
        Problem.Text = problem;
        Problem.IsVisible = problem is not null && ProjectName.Length > 0;
        CreateButton.IsEnabled = problem is null;
    }

    /// <summary>Por qué no se puede crear con ese nombre; <c>null</c> si se puede.</summary>
    private string? ProblemWithName() =>
        ProjectName.Length == 0 ? "Escribe un nombre."
        : ProjectName.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0 || ProjectName.EndsWith('.') ? "Un nombre de archivo no puede llevar \\ / : * ? \" < > | ni acabar en punto."
        : File.Exists(Target) ? "Ya hay un archivo con ese nombre en esa carpeta. Escribe otro."
        : null;

    private async void ShowPreview()
    {
        var asked = (_template, ProjectName.Length > 0 ? ProjectName : "Título");
        if (asked == _asked)
        {
            return;
        }

        _asked = asked;
        var preview = await Task.Run(() => FilePreview.Of(asked._template.Create(asked.Item2)));
        if (_asked == asked)
        {
            Preview.Sheet = preview.Sheets.Count > 0 ? preview.Sheets[0] : null;
        }
    }

    private async Task ChooseFolderAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Carpeta del proyecto",
            SuggestedStartLocation = Directory.Exists(Folder) ? await storage.TryGetFolderFromPathAsync(Folder) : null,
        });
        if (folders is [var folder, ..] && folder.TryGetLocalPath() is { } path)
        {
            Folder = path;
            FolderChosen?.Invoke(path);
            ShowPlace();
        }
    }

    private void Create()
    {
        ShowPlace();
        if (ProblemWithName() is not null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Folder);
            using var file = ProjectFile.New(Target);
            file.Save(_template.Create(ProjectName), [], Settings.UserName, "Al crearlo");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Problem.Text = $"No se pudo crear: {FileErrors.Explain(exception, Target)}";
            Problem.IsVisible = true;
            return;
        }

        Created?.Invoke(Target);
    }
}
