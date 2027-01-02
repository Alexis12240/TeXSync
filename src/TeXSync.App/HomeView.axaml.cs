using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// La pantalla de inicio: empezar algo en blanco o con plantilla, abrir un PDF, y los documentos recientes con su primera
/// página a la vista. Solo dice qué se eligió; abrir y crear es cosa de la ventana.
/// </summary>
public sealed partial class HomeView : UserControl
{
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es");

    private static readonly string[] CodeSample =
    [
        "\\documentclass{article}", "\\title{Título}", string.Empty, "\\begin{document}", "\\maketitle", string.Empty, "\\section{Introducción}", "Escribe aquí.", string.Empty, "\\end{document}",
    ];

    /// <summary>Las primeras páginas de las plantillas, para las hojas de arriba: se dibujan una vez.</summary>
    private static Task<(FilePreview Report, FilePreview Practice, FilePreview Thesis, FilePreview Article)>? _samples;

    private readonly Dictionary<(string Path, DateTime Written), FilePreview?> _previews = [];
    private IReadOnlyList<string> _recent = [];
    private string? _picked;

    public HomeView()
    {
        InitializeComponent();
        Classes.Set("motion", Motion.Enabled);
        WordStart.Click += (_, _) => Start?.Invoke(DocumentFile.Word);
        LatexStart.Click += (_, _) => Start?.Invoke(DocumentFile.Latex);
        SlidesStart.Click += (_, _) => Start?.Invoke(DocumentFile.PowerPoint);
        PdfStart.Click += (_, _) => Browse?.Invoke(true);
        TemplateStart.Click += (_, _) => WithTemplate?.Invoke();
        BrowseButton.Click += (_, _) => Browse?.Invoke(false);
        ReturnButton.Click += (_, _) => Return?.Invoke();
        ClearButton.Click += (_, _) => ClearRecent?.Invoke();
        OpenButton.Click += (_, _) => OpenPicked();
        SearchBox.TextChanged += (_, _) => FillRecent();
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                OpenPicked();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && SearchBox.Text is { Length: > 0 })
            {
                SearchBox.Text = string.Empty;
                e.Handled = true;
            }
        };
        Intro.Finished += () =>
        {
            // Primero lo que se lee sobre la curva; lo demás, cuando ya pasa por su sitio y su fondo es claro.
            if (!_arrives)
            {
                return; // Mientras se preparaba se abrió algo, y la curva ya va a otro sitio.
            }

            _arrives = false;
            Dome.MoveTo(
                Dome.Pose.Home,
                1100,
                (0, () => FrameLog.Moment("el nombre empieza a volar")),
                (0.28, () => Reveal(Top, 0, 420)),
                (0.4, () => Reveal(Question, 16, 520)),
                (0.44, () => Reveal(Below, 30, 560)),
                (0.48, () => Reveal(Starts, 30, 600)),
                (1, () => FrameLog.Moment("termina la apertura")));

            static void Reveal(Control part, double rise, double milliseconds) => _ = Motion.EnterAsync(part, 0, rise, milliseconds);
        };
        Intro.Prepares = PrepareParts;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Intro.Plays)
            {
                Intro.Finish();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) => Fit(e.NewSize.Width);
        FillCode();
    }

    /// <summary>Se eligió algo en blanco de este formato.</summary>
    internal Action<string>? Start { get; set; }

    /// <summary>Elegir un archivo del disco; verdadero, solo PDF.</summary>
    internal Action<bool>? Browse { get; set; }

    internal Action? WithTemplate { get; set; }

    internal Action<string>? Open { get; set; }

    internal Action<string>? Forget { get; set; }

    internal Action? ClearRecent { get; set; }

    /// <summary>Añade al menú de un reciente dónde está y cómo copiarlo.</summary>
    internal Action<Gallery, string>? FillPlaces { get; set; }

    internal Action? Return { get; set; }

    /// <summary>Deja la pantalla lista para la animación al abrir la app, que empieza con <see cref="Intro.Start"/>.</summary>
    internal void PrepareIntro()
    {
        if (Settings.Intro == IntroLength.None || !Motion.Enabled)
        {
            return;
        }

        Body.Opacity = 0; // Ya maquetado: al terminar la animación entra sin esperar.
        Intro.Landing = Mark;
        Dome.Place(Dome.Pose.Opening);
        Intro.Prepare(Settings.Intro == IntroLength.Short);
    }

    /// <summary>
    /// Dibuja las partes del inicio bajo la animación, que las tapa, antes de que hagan falta: la curva y el nombre se mueven sin
    /// esperar por ellas.
    /// </summary>
    private Task PrepareParts()
    {
        if (Body.Opacity > 0)
        {
            return Task.CompletedTask;
        }

        _arrives = true;
        var prepared = Motion.PrepareAsync((Top, []), (Question, []), (Starts, [.. Sheets.Children]), (Below, [.. Below.Children]));
        Body.Opacity = 1;
        return prepared;
    }

    /// <summary>La animación inicial está por dejar paso a esta pantalla.</summary>
    private bool _arrives;

    private Control[] Parts => [Top, Question, Starts, Below];

    /// <summary>Si la animación inicial se dejó a medias, lo que faltaba por entrar se ve ya.</summary>
    private void ShowParts()
    {
        _arrives = false;
        foreach (var part in Parts)
        {
            Motion.ShowPrepared(part);
        }
    }

    /// <summary>Se vuelve de un documento: la curva baja y lo demás se aclara. Mientras baja, lo de delante no se vuelve a dibujar.</summary>
    /// <param name="crosses">La pantalla entera se está aclarando: lo de delante va con ella.</param>
    internal void Enter(bool crosses)
    {
        ShowParts();
        Dome.Place(Dome.Pose.Away);
        Motion.Hold(Body);
        Dome.MoveTo(Dome.Pose.Home, 760);
        DispatcherTimer.RunOnce(() => Motion.Release(Body), TimeSpan.FromMilliseconds(900));
        if (crosses)
        {
            Motion.Show(Body);
        }
        else
        {
            _ = Motion.EnterAsync(Body, 0, 0, 320);
        }
    }

    /// <summary>
    /// Se está abriendo algo. Si está listo en un momento, no cambia nada; si no, el inicio se aparta y la curva baja hasta
    /// llenar la ventana, con el nombre encima, hasta que termine.
    /// </summary>
    internal async Task CoverAsync(string name, Task ready)
    {
        if (IsCovered)
        {
            // Al abrir la app con un archivo ya sale así. Se espera a que la ventana esté a la vista.
            await Task.WhenAll(ready.ContinueWith(_ => { }, TaskScheduler.Default), Task.Delay(250));
            return;
        }

        ShowParts();
        Body.IsHitTestVisible = false;
        await Task.WhenAny(ready, Task.Delay(200));
        if (ready.IsCompleted || !IsVisible)
        {
            return;
        }

        if (!Motion.Enabled)
        {
            ShowNotice($"Abriendo {name}...");
            return;
        }

        Waiting.Text = name;
        Dome.MoveTo(Dome.Pose.Covering(Bounds.Height), 480);
        await Motion.LeaveAsync(Body, -10, 160);
        Body.IsVisible = false;
        Waiting.IsVisible = true;
        _ = Motion.EnterAsync(Waiting, 0, 12, 360);
        await Task.WhenAll(ready.ContinueWith(_ => { }, TaskScheduler.Default), Task.Delay(200));
    }

    /// <summary>Deja la curva llenando la ventana, con el nombre de lo que se abre, sin animación.</summary>
    internal void Cover(string name, double height)
    {
        if (!Motion.Enabled)
        {
            return;
        }

        Waiting.Text = name;
        Body.IsVisible = Body.IsHitTestVisible = false;
        Waiting.IsVisible = true;
        Dome.Place(Dome.Pose.Covering(height));
    }

    /// <summary>Si la curva llena la ventana porque algo se está abriendo.</summary>
    internal bool IsCovered => Waiting.IsVisible;

    /// <summary>Deja el inicio como estaba. Si no se pudo abrir, la curva vuelve a su sitio a la vista.</summary>
    internal void Uncover()
    {
        Body.IsHitTestVisible = true;
        if (!IsCovered)
        {
            return;
        }

        Waiting.IsVisible = false;
        Body.IsVisible = true;
        if (IsVisible)
        {
            Dome.MoveTo(Dome.Pose.Home, 700);
            _ = Motion.EnterAsync(Body, 0, 20, 480, 260);
        }
        else
        {
            Dome.Place(Dome.Pose.Home);
            _ = Motion.EnterAsync(Body, 0, 0, 1);
        }
    }

    /// <summary>Pone al día la pantalla al entrar en ella.</summary>
    /// <param name="recent">Rutas, de la más reciente a la más antigua.</param>
    /// <param name="open">Nombre del documento abierto en esta ventana, al que se puede volver; <c>null</c> si no hay.</param>
    internal async void Refresh(IReadOnlyList<string> recent, string? open)
    {
        _recent = recent;
        ReturnButton.IsVisible = open is not null;
        ReturnText.Text = $"Volver a {open}";
        ShowNotice(null);
        FillRecent();
        if (PdfPage.Sheet is null)
        {
            // Maquetar las muestras no hace esperar a la pantalla: llegan cuando estén.
            var (report, practice, thesis, article) = await (_samples ??= Task.Run(() => (
                Sample(DocumentFile.Word, "Reporte técnico"), Sample(DocumentFile.Word, "Práctica de laboratorio"), Sample(DocumentFile.Latex, "Tarea con ecuaciones"), Sample(DocumentFile.Latex, "Artículo"))));
            (PdfPage.Sheet, FanFront.Sheet, FanRight.Sheet, FanLeft.Sheet) = (report.Sheets[0], practice.Sheets[0], thesis.Sheets[0], article.Sheets[0]);
        }

        static FilePreview Sample(string format, string name) => FilePreview.Of(Templates.For(format).First(t => t.Name == name).Create(name));
    }

    /// <summary>Un aviso abajo, como un archivo que no se pudo abrir.</summary>
    internal void ShowNotice(string? text)
    {
        Notice.IsVisible = text is { Length: > 0 };
        NoticeText.Text = text;
    }

    /// <summary>Reparte el ancho: las hojas llenan la columna, la vista previa sale si cabe y los botones no pisan los de la ventana.</summary>
    private void Fit(double width)
    {
        var column = Math.Min(width - 56, 1080);
        Sheets.Width = Math.Max(column, 832);
        Card.IsVisible = column >= 800 && _picked is not null;
        var taken = Math.Max(0, 138 - ((width - column) / 2));
        Actions.Margin = new Avalonia.Thickness(0, 0, taken, 0);

        // Lo que cede es el nombre del documento al que se vuelve: su icono y sus márgenes ocupan lo demás.
        const double Around = 60;
        var others = Wanted(Mark) + 40 + Wanted(BrowseButton) + Wanted(SettingsButton) + (2 * Actions.Spacing);
        ReturnText.MaxWidth = Math.Clamp(column - taken - others - Around, 0, 220);

        static double Wanted(Control control)
        {
            control.Measure(Size.Infinity);
            return control.DesiredSize.Width;
        }
    }

    private void FillCode()
    {
        for (var i = 0; i < CodeSample.Length; i++)
        {
            var line = CodeSample[i];
            var command = line.StartsWith('\\') ? line.IndexOf('{', StringComparison.Ordinal) is var brace && brace > 0 ? brace : line.Length : 0;
            Code.Children.Add(new TextBlock
            {
                LineHeight = 13.3,
                Inlines =
                [
                    new Run($"{i + 1,4}  ") { Foreground = new SolidColorBrush(Color.Parse("#6F778C")) },
                    new Run(line[..command]) { Foreground = new SolidColorBrush(Color.Parse("#0F766E")) },
                    new Run(line[command..]),
                ],
            });
        }
    }

    private void FillRecent()
    {
        var search = SearchBox.Text?.Trim() ?? string.Empty;
        var shown = _recent.Where(p => p.Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToList();
        ClearButton.IsVisible = SearchLine.IsVisible = _recent.Count > 0;
        RecentList.Children.Clear();
        foreach (var path in shown)
        {
            RecentList.Children.Add(Row(path));
        }

        if (shown.Count == 0)
        {
            RecentList.Children.Add(new TextBlock
            {
                Classes = { "detail" },
                Margin = new Avalonia.Thickness(0, 6),
                Text = _recent.Count == 0 ? "Aquí aparecerán los documentos que abras o guardes, con su primera página a la vista." : $"Ningún reciente tiene «{search}» en su nombre o su carpeta.",
            });
        }

        Pick(_picked is not null && shown.Contains(_picked) ? _picked : shown.FirstOrDefault());
    }

    private Button Row(string path)
    {
        var file = new FileInfo(path);
        var label = new TextBlock();
        var sheet = new Border { Classes = { "sheet" }, Child = label };
        var format = FileSheets.FormatOf(path);
        FileSheets.Set(sheet, label, format);
        var place = $"{FileSheets.KindOf(format)} en {FileSheets.ShortFolder(path)}";
        var when = file.Exists ? Ago(file.LastWriteTime, DateTime.Now) : "Ya no está ahí";
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = Path.GetFileNameWithoutExtension(path), FontSize = 15, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Classes = { "detail" }, Text = place, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        var date = new TextBlock { Classes = { "detail" }, Text = when, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(date, 2);
        var row = new Button
        {
            Classes = { "row", "recent" },
            Tag = path,
            Padding = new Avalonia.Thickness(10),
            Opacity = file.Exists ? 1 : 0.6,
            Content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 16, Children = { sheet, text, date } },
        };
        ToolTip.SetTip(row, path);
        AutomationProperties.SetName(row, $"{Path.GetFileName(path)}, {place}, {when}");
        AutomationProperties.SetHelpText(row, "Intro lo abre");

        // Un clic lo enseña al lado; dos, o Intro, lo abren.
        row.Click += (_, _) => Pick(path);
        row.DoubleTapped += (_, _) => Open?.Invoke(path);
        row.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Open?.Invoke(path);
                e.Handled = true;
            }
        };
        row.ContextFlyout = new GalleryFlyout(action => action(), menu =>
        {
            menu.Command("\ue89e", "Abrir", () => Open?.Invoke(path));
            menu.Command("\ue5cd", "Quitar de la lista", () => Forget?.Invoke(path));
            FillPlaces?.Invoke(menu, path);
        }) { Placement = PlacementMode.Pointer };
        return row;
    }

    private void OpenPicked()
    {
        if (_picked is { } path)
        {
            Open?.Invoke(path);
        }
    }

    /// <summary>Elige un reciente y enseña su primera página, que se lee sin parar la pantalla.</summary>
    private async void Pick(string? path)
    {
        _picked = path;
        foreach (var row in RecentList.Children.OfType<Button>())
        {
            row.Classes.Set("picked", Equals(row.Tag, path));
        }

        Fit(Bounds.Width);
        if (path is null)
        {
            return;
        }

        CardName.Text = Path.GetFileName(path);
        var file = new FileInfo(path);
        var key = (path, file.Exists ? file.LastWriteTimeUtc : default);
        if (!_previews.TryGetValue(key, out var preview))
        {
            ShowPreview(null, "Preparando la vista previa...");
            preview = file.Exists ? await Task.Run(() => FilePreview.Read(path)) : null;
            _previews[key] = preview;
            if (_picked != path)
            {
                return; // Mientras tanto se eligió otro.
            }
        }

        ShowPreview(preview, file.Exists ? "Sin vista previa. Se puede abrir igual." : "El archivo ya no está en esa carpeta.");
    }

    private void ShowPreview(FilePreview? preview, string otherwise)
    {
        CardPage.Sheet = preview?.Sheets.Count > 0 ? preview.Sheets[0] : null;
        (CardPicture.Source as Bitmap)?.Dispose();
        CardPicture.Source = preview?.Picture is { } png ? new Bitmap(new MemoryStream(png)) : null;
        CardNote.Text = preview is null ? otherwise : null;
        CardDetail.Text = preview?.Detail;

        // De una presentación, también las diapositivas que siguen.
        CardStrip.Children.Clear();
        foreach (var slide in preview is { Sheets: [{ Size: var size }, ..] sheets } && size.Width > size.Height ? sheets.Skip(1) : [])
        {
            CardStrip.Children.Add(new Border { CornerRadius = new Avalonia.CornerRadius(3), ClipToBounds = true, Child = new SheetPreview { FillsWidth = true, Sheet = slide } });
        }

        CardStrip.IsVisible = CardStrip.Children.Count > 0;
        CardPaper.MinHeight = preview is null ? 164 : 0;
    }

    /// <summary>Cuándo se guardó, como se dice al hablar: «Hace 12 min», «Ayer», «Lunes», «12 dic».</summary>
    internal static string Ago(DateTime when, DateTime now)
    {
        var days = (now.Date - when.Date).Days;
        var minutes = (int)(now - when).TotalMinutes;
        var text = (days, minutes) switch
        {
            (<= 0, < 1) => "Ahora",
            (<= 0, < 60) => $"Hace {minutes} min",
            (<= 0, _) => $"Hace {minutes / 60} h",
            (1, _) => "Ayer",
            ( < 7, _) => when.ToString("dddd", Spanish),
            _ when when.Year == now.Year => when.ToString("d MMM", Spanish),
            _ => when.ToString("d MMM yyyy", Spanish),
        };
        return char.ToUpper(text[0], Spanish) + text[1..];
    }
}
