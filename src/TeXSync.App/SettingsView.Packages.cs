using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using TeXSync.Tex;

namespace TeXSync.App;

/// <summary>Los paquetes del LaTeX de TeXSync: qué ocupa cada uno, agregar, quitar y recuperar.</summary>
internal sealed partial class SettingsView
{
    /// <summary>Más, y la lista tarda en salir; el resto se pide con un botón.</summary>
    private const int FirstPackages = 60;

    private const int MostFound = 12;

    /// <summary>Lo que se está haciendo, y con qué paquete; sigue aunque se cierre la configuración.</summary>
    private static (string Name, bool Adding)? _packageWork;

    private static string? _packageProblem;

    /// <summary>Lo que hay en el disco; se lee fuera del hilo de la ventana.</summary>
    private sealed record Library(IReadOnlyList<TexPackage> Installed, IReadOnlyList<string> Removed, IReadOnlyList<TexPackage> Available, long Whole)
    {
        private readonly Dictionary<string, string> _about = Available.ToDictionary(p => p.Name, p => p.Description, StringComparer.Ordinal);

        public long Packages { get; } = Installed.Where(p => !p.IsBase).Sum(p => p.Size);

        public string About(string name) => _about.GetValueOrDefault(name, string.Empty);

        public static Library Read() => new(TexPackages.Installed(), TexPackages.Removed(), TexPackages.Available(),
            new DirectoryInfo(TexEngine.Folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Sum(f => f.Length));
    }

    private static void FillPackages(StackPanel rows, Action back)
    {
        var search = new TextBox { PlaceholderText = "Buscar entre los instalados y los que se pueden agregar", CornerRadius = new CornerRadius(8), MinHeight = 36 };
        AutomationProperties.SetName(search, "Buscar paquetes");
        var summary = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var list = new StackPanel { Spacing = 2 };
        AutomationProperties.SetName(list, "Paquetes de LaTeX");
        var (byName, all) = (false, false);
        string? asking = null;
        Library? library = null;

        rows.Children.Add(SettingsControls.Command("\ue5c4", "Volver a LaTeX", null, back));
        rows.Children.Add(new Border { Padding = new Thickness(0, 10, 0, 14), Child = summary });
        rows.Children.Add(search);
        rows.Children.Add(new Border
        {
            Padding = new Thickness(0, 12, 0, 6),
            Child = SettingsControls.Row("Instalados", "Quitar uno no estropea nada: si un documento lo pide, se agrega solo al compilar", SettingsControls.Segments([("Por tamaño", false), ("Por nombre", true)], byName, v =>
            {
                byName = v;
                Show();
            }, "Orden de los paquetes")),
        });

        search.TextChanged += (_, _) => Show();
        Live(list, () => _ = ReadAsync(), h => LatexChanged += h, h => LatexChanged -= h);

        // Los que se agregan solos al compilar también cambian la lista.
        void Arrived() => Dispatcher.UIThread.Post(() => _ = ReadAsync());
        list.AttachedToVisualTree += (_, _) => TexPackages.Changed += Arrived;
        list.DetachedFromVisualTree += (_, _) => TexPackages.Changed -= Arrived;
        rows.Children.Add(list); // Al final: al ponerse a la vista empieza a leer.

        async Task ReadAsync()
        {
            // Al terminar un trabajo se sigue viendo «Quitando…» hasta leer cómo quedó.
            if (library is null || _packageWork is not null)
            {
                Show();
            }

            try
            {
                library = await Task.Run(Library.Read);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Se está quitando LaTeX, o agregando algo: al terminar se vuelve a leer.
                return;
            }

            Show();
        }

        void Show()
        {
            if (library is not { } now)
            {
                summary.Content = new TextBlock { Classes = { "detail" }, Text = "Leyendo los paquetes…" };
                return;
            }

            var text = search.Text?.Trim() ?? string.Empty;
            summary.Content = Summary(now);
            list.Children.Clear();
            if (_packageProblem is { } problem)
            {
                var notice = new TextBlock { Text = problem, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
                notice[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("ErrorBrush");
                AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Polite);
                list.Children.Add(notice);
            }

            // Arriba: al final de la lista nadie los encontraría.
            if (text.Length == 0 && now.Removed.Count > 0)
            {
                list.Children.Add(Heading("Los que quitaste"));
                foreach (var name in now.Removed.Take(MostFound))
                {
                    list.Children.Add(Item(name, now.About(name), null, "Recuperar", () => _ = WorkAsync(name, adding: true)));
                }

                list.Children.Add(Heading("Los que hay"));
            }

            // Lo que ya está no dice para qué sirve; la lista de todos, sí.
            var own = now.Installed.Where(p => !p.IsBase).Select(p => p.Description.Length > 0 ? p : p with { Description = now.About(p.Name) });
            var shown = (text.Length > 0 ? TexPackages.Search(own, text) : byName ? own : own.OrderByDescending(p => p.Size)).ToList();
            foreach (var package in all || text.Length > 0 ? shown : shown.Take(FirstPackages))
            {
                list.Children.Add(asking == package.Name ? Question(now, package) : Item(package.Name, package.Description, Size(package.Size), "Quitar", () =>
                {
                    if (TexPackages.NeededBy(now.Installed, package.Name).Count > 0)
                    {
                        asking = package.Name;
                        Show();
                    }
                    else
                    {
                        _ = WorkAsync(package.Name, adding: false);
                    }
                }));
            }

            if (text.Length == 0)
            {
                if (!all && shown.Count > FirstPackages)
                {
                    var more = Quiet($"Mostrar los {shown.Count}", () =>
                    {
                        all = true;
                        Show();
                    });
                    more.Margin = new Thickness(0, 8, 0, 0);
                    list.Children.Add(more);
                }

                return;
            }

            var have = now.Installed.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            var found = TexPackages.Search(now.Available.Where(p => !have.Contains(p.Name)), text).Take(MostFound).ToList();
            if (found.Count > 0)
            {
                list.Children.Add(Heading("Para agregar"));
                found.ForEach(p => list.Children.Add(Item(p.Name, p.Description, null, "Agregar", () => _ = WorkAsync(p.Name, adding: true))));
            }

            if (now.Installed.FirstOrDefault(p => p.IsBase && p.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } needed)
            {
                list.Children.Add(new TextBlock { Classes = { "detail" }, Text = $"{needed.Name} es de la base de LaTeX y ya está.", Margin = new Thickness(0, 10) });
            }
            else if (shown.Count + found.Count == 0)
            {
                list.Children.Add(new TextBlock { Classes = { "detail" }, Text = "Ningún paquete tiene ese nombre. Prueba con otra palabra; las descripciones están en inglés.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10) });
            }
        }

        Border Question(Library now, TexPackage package)
        {
            var others = TexPackages.NeededBy(now.Installed, package.Name);
            var names = string.Join(", ", others.Take(4).Select(p => p.Name)) + (others.Count > 4 ? $" y {others.Count - 4} más" : string.Empty);
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    Quiet($"Quitar los {others.Count + 1} ({Size(package.Size + others.Sum(p => p.Size))})", () =>
                    {
                        asking = null;
                        _ = WorkAsync(package.Name, adding: false);
                    }),
                    Quiet("Dejarlo", () =>
                    {
                        asking = null;
                        Show();
                    }),
                },
            };
            var box = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10),
                Margin = new Thickness(0, 4),
                Child = new StackPanel { Spacing = 10, Children = { new TextBlock { Text = others.Count == 1 ? $"{names} necesita {package.Name} y se quitaría también." : $"{names} necesitan {package.Name} y se quitarían también.", TextWrapping = TextWrapping.Wrap }, buttons } },
            };
            box[!Border.BackgroundProperty] = new DynamicResourceExtension("SoftBrush");
            AutomationProperties.SetLiveSetting(box, AutomationLiveSetting.Polite);
            return box;
        }
    }

    /// <summary>Lo que ocupa todo, y cuánto de eso se puede quitar.</summary>
    private static StackPanel Summary(Library library)
    {
        var share = library.Whole > 0 ? Math.Clamp((double)library.Packages / library.Whole, 0, 1) : 0;
        var used = new Border { CornerRadius = new CornerRadius(4) };
        used[!Border.BackgroundProperty] = new DynamicResourceExtension("BlueBrush");
        var bar = new Border { Height = 8, CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = new Grid { ColumnDefinitions = [new(share, GridUnitType.Star), new(1 - share, GridUnitType.Star)], Children = { used } } };
        bar[!Border.BackgroundProperty] = new DynamicResourceExtension("LineBrush");
        var count = library.Installed.Count(p => !p.IsBase);
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = $"LaTeX ocupa {Megabytes(library.Whole)}", FontSize = 16, FontWeight = FontWeight.SemiBold },
                bar,
                new TextBlock { Classes = { "detail" }, Text = $"{Megabytes(library.Packages)} son de estos {count} paquetes. El resto es la base, que hace falta para compilar cualquier documento.", TextWrapping = TextWrapping.Wrap },
            },
        };
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 14.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 18, 0, 4) };

    /// <summary>Un paquete y lo que se puede hacer con él. Mientras se agrega o se quita uno, los demás esperan.</summary>
    private static Border Item(string name, string? description, string? size, string action, Action act)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), Children = { new TextBlock { Text = name, FontSize = 14 } } };
        if (!string.IsNullOrEmpty(description))
        {
            text.Children.Add(new TextBlock { Classes = { "detail" }, Text = description, TextTrimming = TextTrimming.CharacterEllipsis });
            ToolTip.SetTip(text, description);
        }

        var room = new TextBlock { Classes = { "detail" }, Text = size, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        Grid.SetColumn(room, 1);
        var working = _packageWork is { } work && work.Name == name ? work.Adding ? "Agregando…" : "Quitando…" : null;
        var button = Quiet(working ?? action, act);
        button.IsEnabled = _packageWork is null;
        button.MinWidth = 96;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(button, $"{working ?? action} {name}");
        Grid.SetColumn(button, 2);
        return new Border { Padding = new Thickness(0, 5), Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Children = { text, room, button } } };
    }

    private static async Task WorkAsync(string name, bool adding)
    {
        if (_packageWork is not null)
        {
            return;
        }

        (_packageWork, _packageProblem) = ((name, adding), null);
        LatexChanged?.Invoke();
        try
        {
            await Task.Run(() => adding ? TexPackages.AddByNameAsync([name]) : TexPackages.RemoveAsync(name));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
        {
            _packageProblem = exception.Message;
        }
        finally
        {
            _packageWork = null;
            LatexChanged?.Invoke();
        }
    }

    private static string Size(long bytes) => bytes < 100_000 ? "menos de 0.1 MB" : $"{(bytes / 1_000_000d).ToString("0.0", CultureInfo.CurrentCulture)} MB";
}
