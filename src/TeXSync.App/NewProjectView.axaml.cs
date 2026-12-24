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

    private string Target => Path.Combine(Folder, ProjectName + _format);

    /// <summary>Empieza de nuevo, con un nombre libre ya puesto y elegido para escribir encima.</summary>
    internal void Start()
    {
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
            if (!DocumentFile.Extensions.Any(e => File.Exists(Path.Combine(Folder, name + e))))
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

        FileSheets.Set(Sheet, SheetText, format);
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
        FileText.Text = ProjectName + _format;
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
            DocumentFile.Save(_template.Create(ProjectName), Target);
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
