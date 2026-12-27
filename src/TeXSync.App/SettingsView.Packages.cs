using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using TeXSync.Distribution;
using TeXSync.Tex;

namespace TeXSync.App;

/// <summary>Los paquetes de un LaTeX, el de TeXSync o cualquier otro del equipo: qué ocupa cada uno, agregar, quitar, recuperar y actualizar.</summary>
internal sealed partial class SettingsView
{
    /// <summary>Más, y la lista tarda en salir; el resto se pide con un botón.</summary>
    private const int FirstPackages = 60;

    private const int MorePackages = 200;
    private const int MostFound = 12;

    /// <summary>Lo que se está haciendo, en qué LaTeX y con qué paquete; sigue aunque se cierre la configuración.</summary>
    private static (string Tex, string Name, string Doing)? _packageWork;

    /// <summary>Por qué falló lo último, y en qué LaTeX: en los paquetes de otro no se enseña.</summary>
    private static (string Tex, string Text)? _packageProblem;

    private enum PackageFilter
    {
        Installed,
        Others,
        Missing,
    }

    private void FillPackages(StackPanel rows, TexDistribution tex, Action back)
    {
        var search = new TextBox { PlaceholderText = "Buscar entre los instalados y los que se pueden agregar", CornerRadius = new CornerRadius(8), MinHeight = 36 };
        AutomationProperties.SetName(search, "Buscar paquetes");
        var summary = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var permission = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var list = new StackPanel { Spacing = 2 };
        AutomationProperties.SetName(list, $"Paquetes de {tex.Name}");
        var document = OpenDocument?.Invoke();
        var (filter, byName, most) = (PackageFilter.Installed, false, FirstPackages);
        string? asking = null, unreadable = null;
        TexLibrary? library = null;
        IReadOnlyList<string>? missing = null;

        rows.Children.Add(SettingsControls.Command("\ue5c4", "Volver a LaTeX", null, back));
        if (TexEngine.Distributions().Where(t => t.CanManage).ToList() is { Count: > 1 } all)
        {
            rows.Children.Add(new Border { Padding = new Thickness(0, 10, 0, 0), Child = SettingsControls.Row("Paquetes de", null, Choice("LaTeX", all.Select(t => (t.Name, t.Id)).ToArray(), tex.Id, id => ShowPackages(all.First(t => t.Id == id)))) });
        }

        rows.Children.Add(new Border { Padding = new Thickness(0, 14), Child = summary });
        rows.Children.Add(permission);
        rows.Children.Add(search);
        List<(string, PackageFilter)> filters = [("Instalados", PackageFilter.Installed), ("Por agregar", PackageFilter.Others)];
        if (document is not null)
        {
            filters.Add(("Faltan en el documento", PackageFilter.Missing));
        }

        var order = new ContentControl();
        order.Content = SettingsControls.Segments([("Por tamaño", false), ("Por nombre", true)], byName, v =>
        {
            byName = v;
            Show();
        }, "Orden de los paquetes");
        var filtering = SettingsControls.Segments(filters, filter, v =>
        {
            (filter, most) = (v, FirstPackages);
            Show();
        }, "Cuáles paquetes");
        filtering.HorizontalAlignment = HorizontalAlignment.Left;
        rows.Children.Add(new Border { Padding = new Thickness(0, 12, 0, 6), Child = new WrapPanel { ItemSpacing = 14, LineSpacing = 8, Children = { filtering, order } } });

        search.TextChanged += (_, _) => Show();
        Live(list, () => _ = ReadAsync(), h => LatexChanged += h, h => LatexChanged -= h);

        // Los que se agregan solos al compilar también cambian la lista; y el permiso, lo que se puede hacer con ella.
        void Arrived() => Dispatcher.UIThread.Post(() => _ = ReadAsync());
        void Allowed() => Dispatcher.UIThread.Post(Show);
        list.AttachedToVisualTree += (_, _) =>
        {
            TexPackages.Changed += Arrived;
            TexEngine.Changed += Allowed;
        };
        list.DetachedFromVisualTree += (_, _) =>
        {
            TexPackages.Changed -= Arrived;
            TexEngine.Changed -= Allowed;
        };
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
                (library, missing) = await Task.Run(async () => (await TexPackages.ReadAsync(tex), document is null ? [] : await TexPackages.NotInAsync(tex, TexPackages.AskedBy(document.Code), document.Directory)));
                unreadable = null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
            {
                if (library is not null || _packageWork is not null)
                {
                    return; // Se está quitando LaTeX, o agregando algo: al terminar se vuelve a leer.
                }

                unreadable = $"No se pudo leer la lista: {SystemErrors.Reason(exception)}";
            }

            Show();
        }

        void Show()
        {
            var may = TexEngine.MayChange(tex);
            permission.Content = tex.Kind == TexKind.Own ? null : Permission(tex, may);
            if (library is not { } now)
            {
                summary.Content = new TextBlock { Classes = { "detail" }, Text = unreadable ?? "Leyendo los paquetes…", TextWrapping = TextWrapping.Wrap };
                return;
            }

            var text = search.Text?.Trim() ?? string.Empty;
            order.IsVisible = filter == PackageFilter.Installed && text.Length == 0;
            summary.Content = Summary(tex, now, may);
            list.Children.Clear();
            if (_packageProblem is { } failed && failed.Tex == tex.Id)
            {
                var notice = new TextBlock { Text = failed.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
                notice[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("ErrorBrush");
                AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Polite);
                list.Children.Add(notice);
            }

            if (text.Length > 0)
            {
                Found(now, may, text);
            }
            else if (filter == PackageFilter.Missing)
            {
                Missing(now, may);
            }
            else if (filter == PackageFilter.Others)
            {
                var have = now.Installed.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
                var others = now.Available.Where(p => !have.Contains(p.Name)).ToList();
                if (now.Problem is { } reason)
                {
                    list.Children.Add(Note(reason));
                }

                Page(others, p => Item(tex, p.Name, p.Description, now.HasSizes ? Size(p.Size) : null, "Agregar", may, () => _ = AddAsync(tex, p.Name)));
            }
            else
            {
                Installed(now, may);
            }
        }

        void Installed(TexLibrary now, bool may)
        {
            // Arriba: al final de la lista nadie los encontraría.
            if (now.Removed.Count > 0)
            {
                list.Children.Add(Heading("Los que quitaste"));
                foreach (var name in now.Removed.Take(MostFound))
                {
                    list.Children.Add(Item(tex, name, now.Available.FirstOrDefault(p => p.Name == name)?.Description, null, "Recuperar", may, () => _ = AddAsync(tex, name)));
                }

                list.Children.Add(Heading("Los que hay"));
            }

            var own = now.Installed.Where(p => !p.IsBase);
            Page([.. byName ? own : own.OrderByDescending(p => p.Size)], p => InstalledItem(now, p, may));
        }

        // Unos cuantos, y un botón para más: un LaTeX completo tiene miles.
        void Page(IReadOnlyList<TexPackage> packages, Func<TexPackage, Control> item)
        {
            foreach (var package in packages.Take(most))
            {
                list.Children.Add(item(package));
            }

            if (packages.Count > most)
            {
                var more = Quiet($"Mostrar más (hay {packages.Count})", () =>
                {
                    most += MorePackages;
                    Show();
                });
                more.Margin = new Thickness(0, 8, 0, 0);
                list.Children.Add(more);
            }
        }

        Control InstalledItem(TexLibrary now, TexPackage package, bool may) => asking == package.Name ? Question(now, package) : Item(tex, package.Name, package.Description, Size(package.Size), "Quitar", may, () =>
        {
            if (TexPackages.NeededBy(now.Installed, package.Name).Count > 0)
            {
                asking = package.Name;
                Show();
            }
            else
            {
                _ = RemoveAsync(tex, package.Name);
            }
        });

        // Se busca en todos, sea cual sea el filtro.
        void Found(TexLibrary now, bool may, string text)
        {
            var shown = TexPackages.Search(now.Installed.Where(p => !p.IsBase), text).Take(FirstPackages).ToList();
            var have = now.Installed.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            var found = TexPackages.Search(now.Available.Where(p => !have.Contains(p.Name)), text).Take(FirstPackages).ToList();
            if (shown.Count > 0)
            {
                list.Children.Add(Heading("Instalados"));
                shown.ForEach(p => list.Children.Add(InstalledItem(now, p, may)));
            }

            if (found.Count > 0)
            {
                list.Children.Add(Heading("Para agregar"));
                found.ForEach(p => list.Children.Add(Item(tex, p.Name, p.Description, now.HasSizes ? Size(p.Size) : null, "Agregar", may, () => _ = AddAsync(tex, p.Name))));
            }

            if (now.Installed.FirstOrDefault(p => p.IsBase && p.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } needed)
            {
                list.Children.Add(Note($"{needed.Name} es de la base de LaTeX y ya está."));
            }
            else if (shown.Count + found.Count == 0)
            {
                list.Children.Add(Note(now.Problem ?? "Ningún paquete tiene ese nombre. Prueba con otra palabra; las descripciones están en inglés."));
            }
        }

        // Lo que pide el documento abierto y este LaTeX no tiene.
        void Missing(TexLibrary now, bool may)
        {
            if (missing is not { Count: > 0 } files)
            {
                list.Children.Add(Note($"No falta ninguno: {tex.Name} tiene todos los paquetes que pide {document!.Name}."));
                return;
            }

            if (files.Count > 1)
            {
                var every = Quiet(_packageWork is { Name: "" } ? "Agregando…" : $"Agregar los {files.Count} que faltan", () => _ = WorkAsync(tex, string.Empty, "Agregando…", () => AddFilesAsync(files)));
                every.IsEnabled = may && _packageWork is null;
                every.Margin = new Thickness(0, 4, 0, 8);
                list.Children.Add(every);
            }

            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                list.Children.Add(Item(tex, file, now.Available.FirstOrDefault(p => p.Name == name)?.Description, null, "Agregar", may, () => _ = WorkAsync(tex, file, "Agregando…", () => AddFilesAsync([file]))));
            }
        }

        async Task AddFilesAsync(IReadOnlyList<string> files)
        {
            if ((await TexPackages.AddAsync(tex, files)).Count == 0)
            {
                throw new IOException($"Ningún paquete de {tex.Name} trae {string.Join(", ", files)}. Puede ser un archivo propio del documento que falta en su carpeta.");
            }
        }

        Border Question(TexLibrary now, TexPackage package)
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
                        _ = RemoveAsync(tex, package.Name);
                    }),
                    Quiet("Dejarlo", () =>
                    {
                        asking = null;
                        Show();
                    }),
                },
            };
            return Soft(new StackPanel { Spacing = 10, Children = { new TextBlock { Text = others.Count == 1 ? $"{names} necesita {package.Name} y se quitaría también." : $"{names} necesitan {package.Name} y se quitarían también.", TextWrapping = TextWrapping.Wrap }, buttons } });
        }
    }

    /// <summary>Un LaTeX que no es de TeXSync no se cambia sin permiso; se da una vez y se puede retirar.</summary>
    private static Border Permission(TexDistribution tex, bool may)
    {
        var box = Soft(SettingsControls.Row($"Permitir que TeXSync cambie {tex.Name}", may
            ? "Puede agregar, quitar y actualizar sus paquetes, y agrega solo los que falten al compilar."
            : "Mientras no lo permitas, aquí solo puedes verlos: TeXSync no le agrega ni le quita nada.", SettingsControls.Switch(may, v => TexSettings.Allow(tex, v), $"Permitir que TeXSync cambie {tex.Name}")));
        box.Margin = new Thickness(0, 0, 0, 14);
        return box;
    }

    private static Border Soft(Control child)
    {
        var box = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10), Margin = new Thickness(0, 4), Child = child };
        box[!Border.BackgroundProperty] = new DynamicResourceExtension("SoftBrush");
        AutomationProperties.SetLiveSetting(box, AutomationLiveSetting.Polite);
        return box;
    }

    /// <summary>Lo que ocupa todo, cuánto de eso se puede quitar, y ponerlo al día.</summary>
    private static StackPanel Summary(TexDistribution tex, TexLibrary library, bool may)
    {
        var packages = library.Installed.Where(p => !p.IsBase).Sum(p => p.Size);
        var share = library.Whole > 0 ? Math.Clamp((double)packages / library.Whole, 0, 1) : 0;
        var used = new Border { CornerRadius = new CornerRadius(4) };
        used[!Border.BackgroundProperty] = new DynamicResourceExtension("BlueBrush");
        var bar = new Border { Height = 8, CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = new Grid { ColumnDefinitions = [new(share, GridUnitType.Star), new(1 - share, GridUnitType.Star)], Children = { used } } };
        bar[!Border.BackgroundProperty] = new DynamicResourceExtension("LineBrush");
        var count = library.Installed.Count(p => !p.IsBase);
        var updating = _packageWork is { } work && work.Tex == tex.Id && work.Name == Everything;
        var update = Quiet(updating ? _packageWork!.Value.Doing : "Actualizar todos", () => _ = WorkAsync(tex, Everything, "Actualizando…", () => TexPackages.UpdateAsync(tex)));
        update.IsEnabled = may && _packageWork is null;
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                SettingsControls.Row($"{tex.Name} ocupa {Megabytes(library.Whole)}", null, update),
                bar,
                new TextBlock { Classes = { "detail" }, Text = $"{Megabytes(packages)} son de {(count == 1 ? "un paquete" : $"{count} paquetes")}. El resto es la base, que hace falta para compilar cualquier documento." + (updating ? " Actualizar puede tardar varios minutos; puedes cerrar esto." : string.Empty), TextWrapping = TextWrapping.Wrap },
            },
        };
    }

    /// <summary>El trabajo es con todos los paquetes, no con uno.</summary>
    private const string Everything = "*";

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 14.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 18, 0, 4) };

    private static TextBlock Note(string text) => new() { Classes = { "detail" }, Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10) };

    /// <summary>Un paquete y lo que se puede hacer con él. Mientras se agrega o se quita uno, los demás esperan.</summary>
    private static Border Item(TexDistribution tex, string name, string? description, string? size, string action, bool may, Action act)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), Children = { new TextBlock { Text = name, FontSize = 14 } } };
        if (!string.IsNullOrEmpty(description))
        {
            text.Children.Add(new TextBlock { Classes = { "detail" }, Text = description, TextTrimming = TextTrimming.CharacterEllipsis });
            ToolTip.SetTip(text, description);
        }

        var room = new TextBlock { Classes = { "detail" }, Text = size, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        Grid.SetColumn(room, 1);
        var working = _packageWork is { } work && work.Tex == tex.Id && work.Name == name ? work.Doing : null;
        var button = Quiet(working ?? action, act);
        button.IsEnabled = may && _packageWork is null;
        button.MinWidth = 96;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(button, $"{working ?? action} {name}");
        Grid.SetColumn(button, 2);
        return new Border { Padding = new Thickness(0, 5), Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Children = { text, room, button } } };
    }

    private static Task AddAsync(TexDistribution tex, string name) => WorkAsync(tex, name, "Agregando…", () => TexPackages.AddByNameAsync(tex, [name]));

    private static Task RemoveAsync(TexDistribution tex, string name) => WorkAsync(tex, name, "Quitando…", () => TexPackages.RemoveAsync(tex, name));

    private static async Task WorkAsync(TexDistribution tex, string name, string doing, Func<Task> work)
    {
        if (_packageWork is not null)
        {
            return;
        }

        (_packageWork, _packageProblem) = ((tex.Id, name, doing), null);
        LatexChanged?.Invoke();
        try
        {
            await Task.Run(work);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
        {
            _packageProblem = (tex.Id, SystemErrors.Tell(exception, "No se pudo terminar"));
        }
        finally
        {
            _packageWork = null;
            LatexChanged?.Invoke();
        }
    }

    private static string Size(long bytes) => bytes < 100_000 ? "menos de 0.1 MB" : $"{(bytes / 1_000_000d).ToString("0.0", CultureInfo.CurrentCulture)} MB";
}
