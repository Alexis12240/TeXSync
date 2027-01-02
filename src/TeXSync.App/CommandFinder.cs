using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace TeXSync.App;

/// <summary>Algo que se puede hacer en la app: cómo se llama, dónde está, qué hace y con qué teclas.</summary>
internal sealed record FoundCommand(string Name, string Place, string? Detail, string? Keys, bool Enabled, Action Run);

/// <summary>El buscador de órdenes: se escribe qué se quiere hacer y se elige, sin saber en qué pestaña está.</summary>
internal sealed class CommandFinder : UserControl
{
    private const int Shown = 50;

    /// <summary>Lo último elegido, que sale primero al abrirlo; vale mientras la app esté abierta.</summary>
    private static readonly List<string> Recent = [];

    private readonly TextBox _box = new() { PlaceholderText = "Qué quieres hacer", MinHeight = 38, FontSize = 15, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ListBox _list = new() { Classes = { "places" }, MaxHeight = 380, Padding = new Thickness(0, 6, 0, 0), Focusable = false };
    private readonly TextBlock _none = new() { Classes = { "detail" }, Margin = new Thickness(10, 12, 10, 8), TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private (FoundCommand Command, string Name, string All)[] _commands = [];

    public CommandFinder()
    {
        AutomationProperties.SetName(this, "Buscar una orden");
        AutomationProperties.SetName(_box, "Qué quieres hacer");
        AutomationProperties.SetName(_list, "Órdenes");
        AutomationProperties.SetLiveSetting(_none, AutomationLiveSetting.Polite);
        _list.ItemTemplate = new FuncDataTemplate<FoundCommand>((c, _) => c is null ? null : Row(c));
        var card = new Border
        {
            Width = 560,
            Margin = new Thickness(24, 6, 24, 32), // Sitio para la sombra.
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 8 28 0 #38000000, 0 1 3 0 #22000000"),
            Child = new StackPanel { Children = { _box, _none, _list } },
        };
        card[!Border.BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        card[!Border.BorderBrushProperty] = new DynamicResourceExtension("LineBrush");
        card[!Avalonia.Controls.Documents.TextElement.ForegroundProperty] = new DynamicResourceExtension("InkBrush");
        Content = card;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;
        _box.PropertyChanged += (_, e) =>
        {
            // TextChanged llega tarde: Intro justo tras escribir elegiría de la lista de antes.
            if (e.Property == TextBox.TextProperty)
            {
                Filter();
            }
        };
        _box.LostFocus += (_, _) => Close();
        _list.AddHandler(PointerPressedEvent, (_, e) => e.PreventGestureRecognition(), RoutingStrategies.Tunnel);
        _list.Tapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            {
                Choose();
            }
        };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    /// <summary>Se cerró con Esc o se eligió algo: el foco vuelve a donde se escribe.</summary>
    public event Action? Left;

    /// <summary>Se eligió algo que ahora no se puede hacer.</summary>
    public event Action<FoundCommand>? Refused;

    internal IReadOnlyList<FoundCommand> Found => [.. _list.Items.OfType<FoundCommand>()];

    internal string Text
    {
        get => _box.Text ?? string.Empty;
        set => _box.Text = value;
    }

    public void Open(IEnumerable<FoundCommand> commands)
    {
        _commands = [.. commands.DistinctBy(c => (c.Name, c.Place)).Select(c => (c, Plain(c.Name), Plain($"{c.Name} {c.Place} {c.Detail}")))];
        IsVisible = true;
        Text = string.Empty;
        Filter();
        UpdateLayout(); // La primera vez aún no está en la ventana y no tomaría el foco.
        _box.Focus();
        _ = Motion.EnterAsync(this, 0, -Motion.Near, Motion.Menu);
    }

    public void Close() => IsVisible = false;

    /// <summary>Hace lo señalado en la lista.</summary>
    internal void Choose()
    {
        if (_list.SelectedItem is not FoundCommand chosen)
        {
            return;
        }

        Close();
        Left?.Invoke();
        if (!chosen.Enabled)
        {
            Refused?.Invoke(chosen);
            return;
        }

        Recent.Remove(chosen.Name);
        Recent.Insert(0, chosen.Name);
        chosen.Run();
    }

    /// <summary>Sin acentos ni mayúsculas: «pagina» encuentra «Número de página».</summary>
    private static string Plain(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();

    private void Filter()
    {
        var words = Plain(Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var whole = string.Join(' ', words);
        List<FoundCommand> found =
        [
            .. _commands.Where(c => words.All(w => c.All.Contains(w, StringComparison.Ordinal)))
                .OrderBy(c => words.Length == 0 ? Recent.IndexOf(c.Command.Name) is >= 0 and var at ? at : int.MaxValue : Distance(c.Name, whole, words))
                .ThenBy(c => c.Command.Enabled ? 0 : 1)
                .Select(c => c.Command)
                .Take(Shown),
        ];
        _list.ItemsSource = found;
        _list.SelectedIndex = found.Count > 0 ? 0 : -1;
        _list.IsVisible = found.Count > 0;
        _none.IsVisible = found.Count == 0;
        _none.Text = $"No hay ninguna orden con «{Text}». Prueba con otra palabra, como «tabla» o «margen».";
    }

    /// <summary>Lo que se parece: el nombre que empieza así, luego el que tiene esas palabras y al final el que solo las dice en su explicación.</summary>
    private static int Distance(string name, string whole, string[] words) =>
        name == whole ? 0
        : name.StartsWith(whole, StringComparison.Ordinal) ? 1
        : words.All(w => $" {name}".Contains($" {w}", StringComparison.Ordinal)) ? 2
        : words.All(w => name.Contains(w, StringComparison.Ordinal)) ? 3
        : words.Any(w => name.Contains(w, StringComparison.Ordinal)) ? 4
        : 5;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        var count = _list.ItemCount;
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                Left?.Invoke();
                break;
            case Key.Enter:
                Choose();
                break;
            case Key.Down or Key.Up when count > 0:
                _list.SelectedIndex = (_list.SelectedIndex + (e.Key == Key.Down ? 1 : count - 1)) % count;
                _list.ScrollIntoView(_list.SelectedIndex);
                break;
            case Key.Tab:
                break; // No hay a dónde ir: la lista se recorre con las flechas.
            default:
                return;
        }

        e.Handled = true;
    }

    private static DockPanel Row(FoundCommand command)
    {
        var keys = new TextBlock { Classes = { "detail" }, Text = command.Keys, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(keys, Dock.Right);
        var row = new DockPanel
        {
            Opacity = command.Enabled ? 1 : 0.55,
            Children =
            {
                keys,
                new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = command.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Classes = { "detail" }, Text = command.Place, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
            },
        };
        AutomationProperties.SetName(row, $"{command.Name}, {command.Place}{(command.Enabled ? string.Empty : ", ahora no se puede")}");
        if (command.Detail is { } detail)
        {
            ToolTip.SetTip(row, detail);
        }

        return row;
    }
}
