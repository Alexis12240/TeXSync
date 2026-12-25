using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using TeXSync.Distribution;
using TeXSync.Tex;

namespace TeXSync.App;

/// <summary>Lo que TeXSync descarga: sus versiones nuevas y el LaTeX pequeño.</summary>
internal sealed partial class SettingsView
{
    private static readonly Uri AllReleases = new("https://github.com/Alexis12240/TeXSync/releases");

    private static double? _latexProgress;
    private static string? _latexProblem;

    private static event Action? LatexChanged;

    /// <summary>Reiniciar para poner la versión nueva: lo hace la ventana, que sabe qué documentos hay abiertos.</summary>
    internal Action? Restart { get; set; }

    /// <summary>Abre una página en el navegador.</summary>
    internal Action<Uri>? Browse { get; set; }

    private void Releases(StackPanel rows)
    {
        var state = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Live(state, () => state.Content = ReleaseState(), h => Updater.Changed += h, h => Updater.Changed -= h);
        Add(rows, state);

        var channels = new UniformGrid { Columns = 2, ColumnSpacing = 10 };
        channels.Children.Add(Channel(UpdateChannel.Stable, "Estable", "Versiones terminadas y probadas. Llegan con menos frecuencia."));
        channels.Children.Add(Channel(UpdateChannel.Preview, "Preliminar", "Lo nuevo en cuanto sale. Puede tener fallos; guarda copia de lo importante."));
        Add(rows, Block("Canal", channels));
        Add(rows, SettingsControls.Row("Cuando salga una versión", "Nunca se reinicia sin preguntarte", SettingsControls.Segments([("Avisar", UpdateMode.Notify), ("Descargar", UpdateMode.Download), ("Nada", UpdateMode.Manual)], Settings.Updates, v => Settings.Updates = v, "Cuando salga una versión")));
        Add(rows, SettingsControls.Command("\ue89e", "Todas las versiones, en GitHub", null, () => Browse?.Invoke(AllReleases)));
    }

    private static RadioButton Channel(UpdateChannel channel, string name, string detail)
    {
        var button = new RadioButton
        {
            Classes = { "option", "tile" },
            GroupName = "canales",
            IsChecked = Settings.Channel == channel,
            VerticalAlignment = VerticalAlignment.Stretch,
            Content = new Border
            {
                Classes = { "themeTile" },
                Padding = new Thickness(14, 12),
                Child = new StackPanel { Spacing = 3, Children = { new TextBlock { Text = name, FontSize = 14.5, FontWeight = FontWeight.SemiBold }, new TextBlock { Classes = { "detail" }, Text = detail, FontWeight = FontWeight.Normal, TextWrapping = TextWrapping.Wrap } } },
            },
        };
        AutomationProperties.SetName(button, $"Canal: {name}. {detail}");
        button.IsCheckedChanged += (_, _) =>
        {
            if (button.IsChecked == true && Settings.Channel != channel)
            {
                Settings.Channel = channel;
                if (Updates.AreSetUp)
                {
                    _ = Updater.CheckAsync();
                }
            }
        };
        return button;
    }

    /// <summary>En qué va: la versión que hay, la que se ofrece y el botón de lo que sigue.</summary>
    private StackPanel ReleaseState()
    {
        var current = AppVersion.Current;
        var offer = Updater.Offer;
        var name = ChannelFile.Name(current.Channel);
        var (icon, title, detail) = Updater.State switch
        {
            _ when !Updates.AreSetUp => ("\ue88e", $"TeXSync {current}", $"Versión del canal {name}. Aún no se ha publicado ninguna versión para descargar."),
            UpdateState.Checking => ("\ue863", "Buscando versiones nuevas", $"Tienes la {current}, del canal {name}"),
            UpdateState.Available => ("\ue923", $"Hay una versión nueva: {offer!.Version}", Offered(offer)),
            UpdateState.Downloading => ("\uf090", $"Descargando la {offer!.Version}", $"{Math.Round(Updater.Progress * 100)} % de {Megabytes(offer.Size)}. Puedes seguir escribiendo."),
            UpdateState.Ready => ("\ue5d5", $"La {offer!.Version} está lista", "Se pone al reiniciar. Tarda unos segundos y tus documentos se quedan como están."),
            UpdateState.Failed => ("\ue000", "Algo falló", Updater.Problem!),
            UpdateState.UpToDate when Updater.Newest is null => ("\ue86c", $"TeXSync {current}", "En este canal aún no hay versiones publicadas."),
            UpdateState.UpToDate when Updater.Newest is { } newest && newest < current => ("\ue86c", $"TeXSync {current}", $"Es más nueva que la última de este canal, la {newest}. Te llegará la siguiente."),
            UpdateState.UpToDate => ("\ue86c", $"TeXSync {current} está al día", Checked()),
            _ => ("\ue88e", $"TeXSync {current}", $"Versión del canal {name}"),
        };
        var mark = SidePieces.Icon(icon, 28);
        mark[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(Updater.State == UpdateState.Failed ? "ErrorBrush" : "BlueBrush");
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 16, 0), Children = { new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, new TextBlock { Classes = { "detail" }, Text = detail, TextWrapping = TextWrapping.Wrap } } };
        AutomationProperties.SetLiveSetting(text.Children[0], AutomationLiveSetting.Polite);
        Grid.SetColumn(text, 1);
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { mark, text } };
        var panel = new StackPanel { Spacing = 14, Children = { head } };
        if (Action() is { } action)
        {
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 2);
            head.Children.Add(action);
        }

        if (Updater.State == UpdateState.Downloading)
        {
            panel.Children.Add(new ProgressBar { Minimum = 0, Maximum = 1, Value = Updater.Progress, MinWidth = 0 });
        }

        if (offer is not null && Updater.State != UpdateState.Checking && offer.Notes.Length > 0)
        {
            var notes = new StackPanel { Spacing = 5 };
            foreach (var note in offer.Notes.Take(12))
            {
                var line = new TextBlock { Text = note, FontSize = 13.5, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(line, 1);
                notes.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("16,*"), Children = { new TextBlock { Text = "•" }, line } });
            }

            var box = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12), Child = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "Qué cambia", FontWeight = FontWeight.SemiBold }, notes } } };
            box[!Border.BackgroundProperty] = new DynamicResourceExtension("SoftBrush");
            panel.Children.Add(box);
        }

        return panel;

        Button? Action() => Updater.State switch
        {
            _ when !Updates.AreSetUp => null,
            UpdateState.Checking or UpdateState.Downloading => null,
            UpdateState.Available when !Updater.IsInstalled => Primary("Verla en GitHub", () => Browse?.Invoke(offer!.Page)),
            UpdateState.Available => Primary("Descargar", () => _ = Updater.DownloadAsync()),
            UpdateState.Ready => Primary("Reiniciar y actualizar", () => Restart?.Invoke()),
            _ => Quiet(Updater.State == UpdateState.Failed ? "Reintentar" : "Buscar ahora", () => _ = Updater.CheckAsync()),
        };

        static string Offered(Release offer) => $"Del {offer.Published.ToString("d 'de' MMMM", CultureInfo.GetCultureInfo("es"))}, {Megabytes(offer.Size)}";

        static string Checked() => Updater.CheckedAt is { } at ? $"Se comprobó a las {at.ToString("t", CultureInfo.CurrentCulture)}" : string.Empty;
    }

    /// <summary>El LaTeX del equipo: si hay, de quién es, y el botón para descargarlo o quitarlo.</summary>
    private ContentControl LatexEngine()
    {
        var row = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Live(row, () => row.Content = Fill(), h => LatexChanged += h, h => LatexChanged -= h);
        return row;

        Control Fill()
        {
            if (_latexProgress is { } progress)
            {
                return new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        SettingsControls.Row(progress < 0.7 ? "Descargando LaTeX" : "Preparando LaTeX", "Puedes cerrar esto y seguir escribiendo", new TextBlock { Text = $"{Math.Round(progress * 100)} %" }),
                        new ProgressBar { Minimum = 0, Maximum = 1, Value = progress, MinWidth = 0 },
                    },
                };
            }

            return TexEngine.Source switch
            {
                TexSource.Own => SettingsControls.Row("LaTeX, instalado", $"El pequeño de TeXSync, con {TexPackages.Installed().Count(p => !p.IsBase)} paquetes además de la base. Los que falten se agregan solos al compilar." + Letters, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Quiet("Ver paquetes", ShowPackages), Quiet("Quitar", RemoveLatex) } }),
                TexSource.Installed => SettingsControls.Row("LaTeX, instalado", "TeXSync usa el que ya tenías en este equipo y no le cambia nada. Si falta un paquete, agrégalo con su gestor.", new Panel()),
                _ when !TexEngine.CanInstall => SettingsControls.Row("LaTeX no está instalado", "Instala TeX Live y TeXSync lo encontrará.", new Panel()),
                _ => SettingsControls.Row("LaTeX no está instalado", _latexProblem ?? $"Descarga {TexEngine.DownloadSize / 1_000_000} MB. Hace el PDF como en una revista y comprueba tu código de verdad; los paquetes se agregan solos según hagan falta.", Primary("Descargar", () => _ = InstallLatexAsync())),
            };
        }
    }

    /// <summary>De dónde salen las letras: en Windows no hace falta descargar otras.</summary>
    private static string Letters => OperatingSystem.IsWindows() ? " Con XeLaTeX y LuaLaTeX usa las fuentes de Windows y Office que ya tienes." : string.Empty;

    /// <summary>Descarga LaTeX; se puede cerrar la configuración mientras. Verdadero si quedó puesto.</summary>
    internal static async Task<bool> InstallLatexAsync()
    {
        if (_latexProgress is not null)
        {
            return false;
        }

        (_latexProgress, _latexProblem) = (0, null);
        LatexChanged?.Invoke();
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (_latexProgress is { } before && value - before >= 0.01)
                {
                    _latexProgress = value;
                    LatexChanged?.Invoke();
                }
            });
            await Task.Run(() => TexEngine.InstallAsync(progress));
            return true;
        }
        catch (Exception exception) when (Download.IsExpected(exception))
        {
            _latexProblem = $"No se pudo: {(exception is HttpRequestException ? "revisa la conexión a internet." : exception.Message)}";
            return false;
        }
        finally
        {
            _latexProgress = null;
            LatexChanged?.Invoke();
        }
    }

    private static async void RemoveLatex()
    {
        try
        {
            await Task.Run(TexEngine.Remove);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _latexProblem = "No se pudo quitar del todo: espera a que termine de compilar y vuelve a intentarlo.";
        }

        LatexChanged?.Invoke();
    }

    /// <summary>Se rellena ahora y con cada cambio, mientras se vea.</summary>
    private static void Live(Control control, Action fill, Action<Action> follow, Action<Action> leave)
    {
        control.AttachedToVisualTree += (_, _) =>
        {
            follow(fill);
            fill();
        };
        control.DetachedFromVisualTree += (_, _) => leave(fill);
    }

    private static Button Primary(string text, Action action) => Click(new Button { Classes = { "primary", "short" }, Content = text }, action);

    private static Button Quiet(string text, Action action) => Click(new Button { Classes = { "quiet" }, Content = text, MinHeight = 34, Padding = new Thickness(14, 0) }, action);

    private static Button Click(Button button, Action action)
    {
        button.Click += (_, _) => action();
        return button;
    }

    private static string Megabytes(long bytes) => $"{(bytes / 1_000_000d).ToString("0", CultureInfo.CurrentCulture)} MB";
}
