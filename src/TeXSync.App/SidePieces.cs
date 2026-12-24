using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>Lo que comparten los paneles de la derecha: su título, quién hizo algo y cuándo.</summary>
internal static class SidePieces
{
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es");

    /// <summary>Colores de las personas; el primero es el de quien usa la app.</summary>
    private static readonly string[] People = ["#1E40AF", "#9D3565", "#0F766E", "#B45309", "#6D28D9", "#0E7490", "#4D7C0F"];

    public static TextBlock Icon(string glyph, double size = 18) => new() { Classes = { "icon" }, Text = glyph, FontSize = size, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>El título de un panel, con sus botones a la derecha.</summary>
    public static DockPanel Header(string title, params Control[] buttons)
    {
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        right.Children.AddRange(buttons);
        DockPanel.SetDock(right, Dock.Right);
        var text = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetHeadingLevel(text, 2);
        return new DockPanel { Margin = new Thickness(16, 12, 8, 8), Children = { right, text } };
    }

    public static Button Button(string glyph, string? text, string tip, Action action)
    {
        var button = new Button { Classes = { "side" }, Content = text is null ? Icon(glyph) : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { Icon(glyph), new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } } } };
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, text ?? tip);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>La inicial de una persona, siempre en el mismo color.</summary>
    public static Border Avatar(string? name)
    {
        var known = string.IsNullOrWhiteSpace(name) ? "?" : name.Trim();
        var color = known == Settings.UserName ? People[0] : People[1 + (int)(known.Aggregate(0u, (h, c) => (h * 31) + c) % (uint)(People.Length - 1))];
        return new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = Brush.Parse(color),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = known[..1].ToUpper(Spanish), FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    /// <summary>El día, como se dice hablando: hoy, ayer, el de la semana o la fecha.</summary>
    public static string Day(DateTimeOffset when, DateTimeOffset now)
    {
        var text = (now.LocalDateTime.Date - when.LocalDateTime.Date).Days switch
        {
            <= 0 => "Hoy",
            1 => "Ayer",
            < 7 => when.LocalDateTime.ToString("dddd", Spanish),
            _ when when.LocalDateTime.Year == now.LocalDateTime.Year => when.LocalDateTime.ToString("d 'de' MMMM", Spanish),
            _ => when.LocalDateTime.ToString("d MMM yyyy", Spanish),
        };
        return char.ToUpper(text[0], Spanish) + text[1..];
    }

    public static string Time(DateTimeOffset when) => when.LocalDateTime.ToString("t", CultureInfo.CurrentCulture);
}
