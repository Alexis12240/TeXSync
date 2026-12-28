using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using TeXSync.Tex;

namespace TeXSync.App;

/// <summary>El documento de LaTeX que está abierto.</summary>
/// <param name="Path">Su archivo; <c>null</c> si todavía no se guardó.</param>
/// <param name="Directory">La carpeta donde están sus archivos.</param>
internal sealed record OpenLatex(string? Path, string Name, string Code, string? Directory);

/// <summary>Los LaTeX de este equipo: cuál se usa, en general y en el documento abierto, y los paquetes de cada uno.</summary>
internal sealed partial class SettingsView
{
    /// <summary>El documento abierto, si es de LaTeX.</summary>
    internal Func<OpenLatex?>? OpenDocument { get; set; }

    /// <summary>Abre una carpeta en el explorador.</summary>
    internal Action<string>? OpenFolder { get; set; }

    private StackPanel LatexEngine()
    {
        var panel = new StackPanel { Spacing = 26 };
        void Changed() => Dispatcher.UIThread.Post(Fill);
        Live(panel, Fill, h => LatexChanged += h, h => LatexChanged -= h);

        // Elegir otro, o darle permiso, cambia lo que se puede hacer con cada uno.
        panel.AttachedToVisualTree += (_, _) => TexEngine.Changed += Changed;
        panel.DetachedFromVisualTree += (_, _) => TexEngine.Changed -= Changed;
        return panel;

        void Fill()
        {
            panel.Children.Clear();
            var all = TexEngine.Distributions();
            if (all.Count > 0)
            {
                List<(string, string)> options = [($"Automático: {all[0].Name}", string.Empty), .. all.Select(t => (t.Name, t.Id))];
                panel.Children.Add(SettingsControls.Row("LaTeX para tus documentos", "Con cuál se compila, se comprueba y se hacen los dibujos", Choice("LaTeX para tus documentos", options, Settings.Latex, v => Settings.Latex = v)));
                if (OpenDocument?.Invoke() is { } document)
                {
                    panel.Children.Add(ForDocument(document, all));
                }

                panel.Children.Add(new StackPanel { Spacing = 18, Children = { new TextBlock { Text = all.Count == 1 ? "En este equipo hay uno" : $"En este equipo hay {all.Count}", FontSize = 14.5, FontWeight = Avalonia.Media.FontWeight.SemiBold } } });
                var list = (StackPanel)panel.Children[^1];
                foreach (var tex in all)
                {
                    list.Children.Add(Distribution(tex));
                }
            }

            if (_latexProgress is { } progress)
            {
                panel.Children.Add(new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        SettingsControls.Row(progress < 0.7 ? "Descargando LaTeX" : "Preparando LaTeX", "Puedes cerrar esto y seguir escribiendo", new TextBlock { Text = $"{Math.Round(progress * 100)} %" }),
                        new ProgressBar { Minimum = 0, Maximum = 1, Value = progress, MinWidth = 0 },
                    },
                });
            }
            else if (all.Count == 0)
            {
                panel.Children.Add(!TexEngine.CanInstall
                    ? SettingsControls.Row("LaTeX no está instalado", "Instala TeX Live y TeXSync lo encontrará.", new Panel())
                    : SettingsControls.Row("LaTeX no está instalado", _latexProblem ?? $"Descarga {TexEngine.DownloadSize / 1_000_000} MB. Hace el PDF como en una revista y comprueba tu código de verdad; los paquetes se agregan solos según hagan falta.", Primary("Descargar", () => _ = InstallLatexAsync())));
            }
            else if (TexEngine.CanInstall && !TexEngine.HasOwn)
            {
                panel.Children.Add(SettingsControls.Row("El pequeño de TeXSync", _latexProblem ?? $"También puedes tener uno aparte: descarga {TexEngine.DownloadSize / 1_000_000} MB y no toca los que ya tienes.", Quiet("Descargar", () => _ = InstallLatexAsync())));
            }
        }
    }

    private static Grid ForDocument(OpenLatex document, IReadOnlyList<TexDistribution> all)
    {
        var program = TexCompiler.ProgramFor(document.Code) switch { "xelatex" => "XeLaTeX", "lualatex" => "LuaLaTeX", _ => "pdfLaTeX" };
        if (document.Path is not { } path)
        {
            return SettingsControls.Row("LaTeX de este documento", "Guárdalo para poder elegirle uno propio", new Panel());
        }

        var missing = TexEngine.For(path) is { } used && used.Find(program.ToLowerInvariant()) is null ? $", y {used.Name} no lo tiene" : string.Empty;
        return SettingsControls.Row("LaTeX de este documento", $"{document.Name} pide {program}{missing}. Se recuerda en este equipo", Choice("LaTeX de este documento", [("El de todos", string.Empty), .. all.Select(t => (t.Name, t.Id))], TexSettings.Of(path), v => TexSettings.Choose(path, v)));
    }

    /// <summary>Un LaTeX: dónde está, qué puede hacerle TeXSync y sus paquetes.</summary>
    private Grid Distribution(TexDistribution tex)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (tex.CanManage)
        {
            var packages = Quiet("Ver paquetes", () => ShowPackages(tex));
            AutomationProperties.SetName(packages, $"Ver paquetes de {tex.Name}");
            buttons.Children.Add(packages);
        }

        if (tex.Kind == TexKind.Own)
        {
            buttons.Children.Add(Quiet("Quitar", RemoveLatex));
        }
        else
        {
            var folder = Quiet("Abrir carpeta", () => OpenFolder?.Invoke(tex.Folder));
            AutomationProperties.SetName(folder, $"Abrir la carpeta de {tex.Name}");
            buttons.Children.Add(folder);
        }

        var about = tex.Kind == TexKind.Own ? "Los paquetes que falten se agregan solos al compilar." + Letters
            : !tex.CanManage ? $"{tex.Folder}. Vino con el sistema, que es quien lleva sus paquetes."
            : TexEngine.MayChange(tex) ? $"{tex.Folder}. TeXSync puede agregarle y quitarle paquetes."
            : $"{tex.Folder}. TeXSync lo usa sin cambiarle nada, hasta que se lo permitas.";
        return SettingsControls.Row(tex.Name, about, buttons);
    }
}
