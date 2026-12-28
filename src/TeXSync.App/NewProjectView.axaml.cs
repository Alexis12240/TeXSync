using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TeXSync.Model;
using TeXSync.Rendering;
using Border = Avalonia.Controls.Border;

namespace TeXSync.App;

/// <summary>
/// Proyecto nuevo: el formato, las plantillas por grupos con su primera página, y al lado las páginas de la elegida, el nombre
/// y dónde se guardará. Crea el archivo en esa carpeta; nunca escribe sobre uno que ya existe. También guarda las plantillas
/// propias.
/// </summary>
public sealed partial class NewProjectView : UserControl
{
    private string _format = DocumentFile.Word;
    private Template _template = Templates.All[0];

    /// <summary>Las miniaturas ya maquetadas, por formato y nombre. Las de las propias se olvidan al cambiar la carpeta.</summary>
    private static readonly ConcurrentDictionary<(string Format, string Name), PrintSheet> Thumbs = [];

    /// <summary>Cambia al enseñar otro formato: las miniaturas que faltaban del anterior ya no se maquetan.</summary>
    private int _shelf;

    private IReadOnlyList<PrintSheet> _pages = [];
    private int _page;
    private string _pagesDetail = string.Empty;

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
        RenameButton.Click += (_, _) => _ = RenameAsync(_template);
        RemoveButton.Click += (_, _) => _ = RemoveAsync(_template);
        PreviousButton.Click += (_, _) => TurnTo(_page - 1);
        NextButton.Click += (_, _) => TurnTo(_page + 1);
        SizeChanged += (_, e) =>
        {
            // En una ventana baja, primero el nombre y Crear: la vista grande sobra, porque ya están las miniaturas.
            Showcase.IsVisible = e.NewSize.Height >= 600;
            About.IsVisible = e.NewSize.Height >= 500;
            Side.Width = e.NewSize.Width >= 900 ? 340 : 280;
        };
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

    private void ChooseFormat(string format, string? template = null)
    {
        _format = format;
        foreach (var chip in Formats.Children.OfType<RadioButton>())
        {
            chip.IsChecked = Equals(chip.Tag, format);
        }

        FillShelf(template);
        Shelf.Offset = default;
        ShowPlace();
    }

    /// <summary>Enseña las plantillas del formato, por grupos, y elige una: la de ese nombre o la primera.</summary>
    private void FillShelf(string? chosen = null)
    {
        var templates = Templates.For(_format);
        Choices.Children.Clear();
        var waiting = new List<(Template Template, SheetPreview Thumb)>();
        foreach (var group in templates.GroupBy(t => t.Category))
        {
            var tiles = new WrapPanel();
            foreach (var template in group)
            {
                var thumb = new SheetPreview { FillsWidth = true, Sheet = Thumbs.GetValueOrDefault((template.Format, template.Name)) };
                tiles.Children.Add(Tile(template, thumb));
                if (thumb.Sheet is null)
                {
                    waiting.Add((template, thumb));
                }
            }

            if (group.Key == Templates.Start)
            {
                tiles.Children.Add(AddTile());
            }

            Choices.Children.Add(new TextBlock { Classes = { "group" }, Text = group.Key, [AutomationProperties.HeadingLevelProperty] = 2 });
            Choices.Children.Add(tiles);
        }

        ChooseTemplate(templates.FirstOrDefault(t => t.Name == chosen) ?? templates[0]);
        _ = FillThumbsAsync(waiting, ++_shelf);
    }

    /// <summary>Maqueta las miniaturas que faltan, una tras otra y sin hacer esperar a la pantalla.</summary>
    private async Task FillThumbsAsync(List<(Template Template, SheetPreview Thumb)> waiting, int shelf)
    {
        foreach (var (template, thumb) in waiting)
        {
            var sheet = await Task.Run(() => FirstPage(template));
            if (sheet is not null)
            {
                Thumbs[(template.Format, template.Name)] = sheet;
                thumb.Sheet = sheet;
            }

            if (shelf != _shelf)
            {
                return;
            }
        }

        static PrintSheet? FirstPage(Template template) => PagesOf(template, template.IsMine || template.IsBlank ? "Título" : template.Name, 1) is { Sheets: [var first, ..] } ? first : null;
    }

    /// <summary>Las páginas de una plantilla; <c>null</c> si es propia y ya no se puede leer.</summary>
    private static FilePreview? PagesOf(Template template, string title, int most)
    {
        try
        {
            return FilePreview.Of(template.Create(title), most);
        }
        catch (Exception exception) when (template.IsMine && FileErrors.IsOpening(exception))
        {
            return null;
        }
    }

    private RadioButton Tile(Template template, SheetPreview thumb)
    {
        var slides = template.Format == DocumentFile.PowerPoint;
        var content = new StackPanel
        {
            Spacing = 7,
            Width = slides ? 168 : 116,
            Children =
            {
                new Border { Classes = { "thumb" }, Height = slides ? 95 : 150, Child = thumb },
                new TextBlock { Text = template.Name, FontSize = 13, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        var tile = new RadioButton { Classes = { "tile" }, GroupName = "plantilla", Content = content, Tag = template };
        AutomationProperties.SetName(tile, template.Name);
        AutomationProperties.SetHelpText(tile, template.Detail);
        tile.Click += (_, _) => ChooseTemplate(template);
        tile.DoubleTapped += (_, _) => Create();
        return tile;
    }

    /// <summary>El sitio para agregar una plantilla propia, después de las que haya.</summary>
    private Button AddTile()
    {
        var slides = _format == DocumentFile.PowerPoint;
        var icon = new TextBlock { Classes = { "icon" }, Text = "\ue145", FontSize = 34, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("BlueBrush");
        var tile = new Button
        {
            Classes = { "tile" },
            Content = new StackPanel
            {
                Spacing = 7,
                Width = slides ? 168 : 116,
                Children =
                {
                    new Border { Classes = { "thumb", "add" }, Height = slides ? 95 : 150, Child = icon },
                    new TextBlock { Text = "Agregar un archivo", FontSize = 13, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap },
                },
            },
        };
        AutomationProperties.SetName(tile, "Agregar una plantilla");
        ToolTip.SetTip(tile, "Usar como plantilla un archivo tuyo, como el Word de un profesor");
        tile.Click += (_, _) => _ = AddAsync();
        return tile;
    }

    private void ChooseTemplate(Template template)
    {
        _template = template;
        foreach (var tile in Tiles)
        {
            tile.IsChecked = ReferenceEquals(tile.Tag, template);
        }

        TemplateName.Text = template.Name;
        TemplateDetail.Text = template.Detail;
        MineActions.IsVisible = template.IsMine;
        _page = 0;
        ShowPreview();
    }

    internal IEnumerable<RadioButton> Tiles => Choices.Children.OfType<WrapPanel>().SelectMany(p => p.Children).OfType<RadioButton>();

    // ---- Plantillas propias ----

    /// <summary>Pide un archivo y lo guarda como plantilla.</summary>
    private async Task AddAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window window)
        {
            return;
        }

        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Agregar una plantilla", FileTypeFilter = DocumentFile.OpenTypes });
        if (files is not [var file, ..] || file.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            var document = await Task.Run(() => DocumentFile.Load(path));
            var format = DocumentFile.FormatOf(DocumentFile.IsPdf(path) || ProjectFile.IsProject(path) ? string.Empty : path, document);
            if (await AskNameAsync(window, Path.GetFileNameWithoutExtension(path)) is { } name)
            {
                await Task.Run(() => MyTemplates.Add(document, name, format));
                ChooseFormat(format, name);
                Tiles.FirstOrDefault(t => t.IsChecked == true)?.BringIntoView();
            }
        }
        catch (Exception exception) when (FileErrors.IsOpening(exception))
        {
            ShowProblem($"No se pudo agregar: {FileErrors.ExplainOpening(exception)}");
        }
    }

    /// <summary>El nombre de una plantilla nueva; <c>null</c> si se canceló.</summary>
    internal static Task<string?> AskNameAsync(Window window, string proposal) => Prompt.TextAsync(
        window,
        "¿Cómo se llama la plantilla?",
        "Saldrá arriba en Proyecto nuevo, junto a En blanco. Donde escribas [Título], [Autor] o [Fecha], cada proyecto llevará los suyos.",
        MyTemplates.Suggest(proposal),
        "Guardar",
        name => MyTemplates.IsFree(name),
        "Ese nombre ya lo tiene otra plantilla o lleva \\ / : * ? \" < > |.");

    private async Task RenameAsync(Template template)
    {
        if (TopLevel.GetTopLevel(this) is not Window window
            || await Prompt.TextAsync(window, "Nuevo nombre de la plantilla", "Los proyectos que hiciste con ella no cambian.", template.Name, "Cambiar", name => MyTemplates.IsFree(name, template.Name), "Ese nombre ya lo tiene otra plantilla o lleva \\ / : * ? \" < > |.") is not { } name)
        {
            return;
        }

        Change(template, () => MyTemplates.Rename(template.Name, name), name);
    }

    private async Task RemoveAsync(Template template)
    {
        if (TopLevel.GetTopLevel(this) is Window window
            && await Prompt.ChooseAsync(window, $"¿Quitar la plantilla «{template.Name}»?", "Se borra de este equipo. Los proyectos que hiciste con ella no cambian.", [("Quitar", true)]) == true)
        {
            Change(template, () => MyTemplates.Remove(template.Name), null);
        }
    }

    private void Change(Template template, Action change, string? chosen)
    {
        try
        {
            change();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowProblem($"No se pudo cambiar la plantilla: {FileErrors.Explain(exception, null)}");
            return;
        }

        Thumbs.TryRemove((template.Format, template.Name), out _);
        FillShelf(chosen);
    }

    private void ShowProblem(string text)
    {
        Problem.Text = text;
        Problem.IsVisible = true;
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
        KindButton.Content = _project ? $"Solo el {_format}" : "Como proyecto .tsync";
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
        var preview = await Task.Run(() => PagesOf(asked._template, asked.Item2, 40));
        if (_asked != asked)
        {
            return;
        }

        _pages = preview?.Sheets ?? [];
        _pagesDetail = preview?.Detail ?? "No se puede leer: quítala y vuelve a agregarla";
        TurnTo(Math.Min(_page, Math.Max(_pages.Count - 1, 0)));
    }

    /// <summary>Enseña esa página de la plantilla elegida.</summary>
    private void TurnTo(int page)
    {
        _page = page;
        Preview.Sheet = page < _pages.Count ? _pages[page] : null;
        Page.Width = Preview.Sheet is { Size: { } size } && size.Width > size.Height ? 300 : 224;
        PageText.Text = _pages.Count > 1 ? $"{page + 1} de {_pagesDetail}" : _pagesDetail;
        PreviousButton.IsVisible = NextButton.IsVisible = _pages.Count > 1;
        PreviousButton.IsEnabled = page > 0;
        NextButton.IsEnabled = page < _pages.Count - 1;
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
            ShowProblem($"No se pudo crear: {FileErrors.Explain(exception, Target)}");
            return;
        }

        Created?.Invoke(Target);
    }
}
