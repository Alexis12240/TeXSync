using System.Collections.Immutable;
using System.Net.Http;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TeXSync.Distribution;
using TeXSync.Formats.Bibliography;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Administrar fuentes, como el de Word: la lista de obras del documento y sus datos, que se escriben, se importan de
/// otros gestores (BibTeX, RIS, CSL-JSON) o se traen de Crossref por su DOI. Devuelve las obras, o <c>null</c> si se
/// cancela.
/// </summary>
public sealed partial class SourcesDialog : Window
{
    private static readonly (WorkType Type, string Name, string Container)[] Types =
    [
        (WorkType.Article, "Artículo de revista", "Revista"),
        (WorkType.Book, "Libro", "Colección"),
        (WorkType.Chapter, "Capítulo de libro", "Libro"),
        (WorkType.Conference, "Artículo de congreso", "Actas o congreso"),
        (WorkType.Thesis, "Tesis", "Universidad"),
        (WorkType.Report, "Informe", "Institución"),
        (WorkType.Web, "Página web", "Sitio web"),
        (WorkType.Other, "Otro", "Publicado en"),
    ];

    private static readonly HttpClient Http = new(Connection.NewHandler()) { Timeout = TimeSpan.FromSeconds(20), DefaultRequestHeaders = { { "User-Agent", "TeXSync (editor de documentos libre)" } } };

    private readonly CitationStyle _style;
    private readonly List<Work> _works;
    private bool _filling;

    public SourcesDialog()
        : this([], CitationStyle.Apa)
    {
    }

    internal SourcesDialog(ImmutableArray<Work> works, CitationStyle style)
    {
        InitializeComponent();
        _style = style;
        _works = [.. works];
        Type.ItemsSource = Types.Select(t => t.Name).ToList();
        foreach (var box in new[] { Key, Authors, WorkTitle, Container, Year, Volume, Issue, WorkPages, Publisher, Place, Edition, Editors, WorkDoi, Url })
        {
            box.TextChanged += (_, _) => Store();
        }

        Type.SelectionChanged += (_, _) => Store();
        List.SelectionChanged += (_, _) => ShowCurrent();
        NewButton.Click += (_, _) => Add([new Work(Unique("fuente"), WorkType.Article)]);
        RemoveButton.Click += (_, _) => Remove();
        ImportButton.Click += async (_, _) => await ImportAsync();
        ExportButton.Click += async (_, _) => await ExportAsync();
        DoiButton.Click += async (_, _) => await FetchDoiAsync();
        Doi.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                await FetchDoiAsync();
            }
        };
        OkButton.Click += (_, _) => Close((ImmutableArray<Work>?)[.. _works]);
        CancelButton.Click += (_, _) => Close(null);
        Refill(0);
    }

    private Work? Current => List.SelectedIndex >= 0 && List.SelectedIndex < _works.Count ? _works[List.SelectedIndex] : null;

    private static string Label(Work w) =>
        (w.Creators.IsEmpty ? string.Empty : w.Creators[0].Family + (w.Creators.Length > 1 ? " et al." : string.Empty) + " ")
        + (w.Year is { } year ? "(" + year + ") " : string.Empty) + (w.Title ?? w.Key);

    private void Refill(int select)
    {
        _filling = true;
        List.ItemsSource = _works.Select(Label).ToList();
        _filling = false;
        List.SelectedIndex = _works.Count == 0 ? -1 : Math.Clamp(select, 0, _works.Count - 1);
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        if (_filling)
        {
            return;
        }

        _filling = true;
        var work = Current;
        Form.IsEnabled = RemoveButton.IsEnabled = work is not null;
        ExportButton.IsEnabled = _works.Count > 0;
        static string People(IEnumerable<PersonName> names) => string.Join("\n", names.Select(n => n.Given.Length > 0 ? n.Family + ", " + n.Given : n.Family));
        Type.SelectedIndex = work is null ? -1 : Array.FindIndex(Types, t => t.Type == work.Type);
        Key.Text = work?.Key;
        Authors.Text = work is null ? null : People(work.Authors);
        Editors.Text = work is null ? null : People(work.Editors);
        WorkTitle.Text = work?.Title;
        Container.Text = work?.Container;
        Year.Text = work?.Year;
        Volume.Text = work?.Volume;
        Issue.Text = work?.Issue;
        WorkPages.Text = work?.Pages;
        Publisher.Text = work?.Publisher;
        Place.Text = work?.Place;
        Edition.Text = work?.Edition;
        WorkDoi.Text = work?.Doi;
        Url.Text = work?.Url;
        _filling = false;
        ShowPreview();
    }

    /// <summary>Guarda lo escrito en la obra elegida.</summary>
    private void Store()
    {
        if (_filling || Current is not { } work)
        {
            return;
        }

        static string? Text(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();
        static ImmutableArray<PersonName> People(TextBox box) =>
            [.. (box.Text ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(PersonName.Parse)];
        var key = Text(Key) is { } typed && typed.All(c => !char.IsWhiteSpace(c) && c is not (',' or '{' or '}')) ? typed : work.Key;
        if (key != work.Key && _works.Exists(w => w.Key == key))
        {
            key = work.Key;
        }

        var index = List.SelectedIndex;
        _works[index] = work with
        {
            Key = key,
            Type = Type.SelectedIndex >= 0 ? Types[Type.SelectedIndex].Type : work.Type,
            Authors = People(Authors),
            Editors = People(Editors),
            Title = Text(WorkTitle),
            Container = Text(Container),
            Year = Text(Year),
            Volume = Text(Volume),
            Issue = Text(Issue),
            Pages = Text(WorkPages),
            Publisher = Text(Publisher),
            Place = Text(Place),
            Edition = Text(Edition),
            Doi = Text(WorkDoi) is { } doi ? CslJson.CleanDoi(doi) : null,
            Url = Text(Url),
        };
        _filling = true;
        List.ItemsSource = _works.Select(Label).ToList();
        List.SelectedIndex = index;
        _filling = false;
        ShowPreview();
    }

    private void ShowPreview()
    {
        Preview.Inlines?.Clear();
        if (Current is not { } work)
        {
            return;
        }

        ContainerLabel.Text = Types.FirstOrDefault(t => t.Type == work.Type).Container ?? "Publicado en";
        foreach (var piece in Citations.Entry(_style, work, List.SelectedIndex + 1))
        {
            Preview.Inlines?.Add(new Run(piece.Text) { FontStyle = piece.Italic ? FontStyle.Italic : FontStyle.Normal });
        }
    }

    private string Unique(string key)
    {
        var unique = key;
        for (var n = 2; _works.Exists(w => w.Key == unique); n++)
        {
            unique = key + n;
        }

        return unique;
    }

    /// <summary>Añade obras; una con la clave de otra que ya está la sustituye si es la misma obra (mismo DOI o título).</summary>
    private void Add(IEnumerable<Work> works)
    {
        var last = -1;
        foreach (var work in works)
        {
            var same = _works.FindIndex(w => (w.Doi is not null && string.Equals(w.Doi, work.Doi, StringComparison.OrdinalIgnoreCase))
                || (w.Title is not null && string.Equals(w.Title, work.Title, StringComparison.OrdinalIgnoreCase) && w.Year == work.Year));
            if (same >= 0)
            {
                _works[same] = work with { Key = _works[same].Key };
                last = same;
                continue;
            }

            _works.Add(work with { Key = Unique(work.Key) });
            last = _works.Count - 1;
        }

        Refill(last);
    }

    private void Remove()
    {
        if (List.SelectedIndex is >= 0 and var index)
        {
            _works.RemoveAt(index);
            Refill(index);
        }
    }

    private void Tell(string message)
    {
        Status.Text = message;
        Status.IsVisible = message.Length > 0;
    }

    private async Task ImportAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importar fuentes",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Fuentes (BibTeX, RIS, CSL-JSON)") { Patterns = ["*.bib", "*.ris", "*.json", "*.txt"] },
                new FilePickerFileType("Todos los archivos") { Patterns = ["*"] },
            ],
        });
        var count = 0;
        foreach (var file in files)
        {
            try
            {
                await using var stream = await file.OpenReadAsync();
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var text = await reader.ReadToEndAsync();
                var works = Read(file.Name, text);
                Add(works);
                count += works.Length;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Tell("No se pudo leer " + file.Name + ": " + error.Message);
                return;
            }
        }

        if (files.Count > 0)
        {
            Tell(count == 0 ? "No se encontraron fuentes en el archivo." : count == 1 ? "Se importó 1 fuente." : $"Se importaron {count} fuentes.");
        }
    }

    /// <summary>Lee un archivo de fuentes por su contenido: <c>@</c> es BibTeX, <c>{</c> o <c>[</c> CSL-JSON y <c>TY  -</c> RIS.</summary>
    internal static ImmutableArray<Work> Read(string name, string text)
    {
        var start = text.TrimStart();
        return name.EndsWith(".bib", StringComparison.OrdinalIgnoreCase) || start.StartsWith('@') ? BibFile.Read(text)
            : start.StartsWith('{') || start.StartsWith('[') ? CslJson.Read(text)
            : RisFile.Read(text);
    }

    private async Task ExportAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar fuentes",
            SuggestedFileName = "referencias.bib",
            DefaultExtension = "bib",
            FileTypeChoices =
            [
                new FilePickerFileType("BibTeX") { Patterns = ["*.bib"] },
                new FilePickerFileType("RIS") { Patterns = ["*.ris"] },
            ],
        });
        if (file is null)
        {
            return;
        }

        var text = file.Name.EndsWith(".ris", StringComparison.OrdinalIgnoreCase) ? RisFile.Write(_works) : BibFile.Write(_works);
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        await writer.WriteAsync(text);
        Tell("Se exportaron las fuentes a " + file.Name + ".");
    }

    /// <summary>Trae los datos de un DOI de Crossref: solo el DOI sale del equipo.</summary>
    private async Task FetchDoiAsync()
    {
        var doi = CslJson.CleanDoi(Doi.Text ?? string.Empty);
        if (!doi.StartsWith("10.", StringComparison.Ordinal) || !doi.Contains('/', StringComparison.Ordinal))
        {
            Tell("Escribe un DOI, que empieza por «10.» (por ejemplo 10.1038/nature12373).");
            return;
        }

        DoiButton.IsEnabled = false;
        Tell("Buscando " + doi + " en Crossref…");
        try
        {
            var json = await Http.GetStringAsync(CslJson.CrossrefUri(doi));
            var works = CslJson.Read(json);
            Add(works);
            Doi.Text = string.Empty;
            Tell(works.IsEmpty ? "Crossref no devolvió datos." : "Se añadió «" + (works[0].Title ?? doi) + "».");
        }
        catch (HttpRequestException error)
        {
            Tell(error.StatusCode == System.Net.HttpStatusCode.NotFound ? "Crossref no conoce ese DOI." : "No se pudo consultar Crossref: " + error.Message);
        }
        catch (Exception error) when (error is TaskCanceledException or System.Text.Json.JsonException)
        {
            Tell("No se pudo consultar Crossref: " + error.Message);
        }
        finally
        {
            DoiButton.IsEnabled = true;
        }
    }
}
