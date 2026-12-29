using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace TeXSync.App;

/// <summary>El aviso de que hay una versión nueva, en una esquina. No tapa lo que se escribe ni quita el teclado, y se puede cerrar.</summary>
internal sealed class UpdateNotice : Border
{
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, FontSize = 14.5, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detail = new() { Classes = { "detail" }, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _action = new() { Classes = { "primary", "short" } };

    public UpdateNotice()
    {
        (Width, CornerRadius, Padding, Margin) = (336, new CornerRadius(12), new Thickness(16, 14), new Thickness(0, 0, 18, 40));
        (HorizontalAlignment, VerticalAlignment, BorderThickness, IsVisible) = (HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(1), false);
        BoxShadow = BoxShadows.Parse("0 12 32 0 #40000000");
        this[!BackgroundProperty] = new DynamicResourceExtension("CardBrush");
        this[!BorderBrushProperty] = new DynamicResourceExtension("LineBrush");
        this[!Avalonia.Controls.Documents.TextElement.ForegroundProperty] = new DynamicResourceExtension("InkBrush");
        AutomationProperties.SetLiveSetting(_title, AutomationLiveSetting.Polite);
        var more = new Button { Classes = { "quiet" }, Content = "Ver qué cambia", MinHeight = 32, Padding = new Thickness(12, 0) };
        more.Click += (_, _) => Details?.Invoke();
        _action.Click += (_, _) => Accepted?.Invoke();
        var close = SidePieces.Button("\ue5cd", null, "Ahora no", Updater.Dismiss);
        close.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(close, Dock.Right);
        Child = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new DockPanel { Children = { close, new StackPanel { Spacing = 3, Children = { _title, _detail } } } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _action, more } },
            },
        };
    }

    public event Action? Accepted;

    public event Action? Details;

    public void Sync()
    {
        var shown = IsVisible;
        IsVisible = Updater.HasNews;
        if (!IsVisible || Updater.Offer is not { } offer)
        {
            return;
        }

        var ready = Updater.State == UpdateState.Ready;
        var version = offer.Version.ToString().Replace('-', '\u2011'); // Que no se parta.
        _title.Text = ready ? $"TeXSync {version} está listo para poner" : $"Hay una versión nueva: {version}";
        _detail.Text = offer.Notes.FirstOrDefault() ?? "Mejoras y arreglos";
        _action.Content = ready ? "Reiniciar y actualizar" : "Descargar";
        if (!shown)
        {
            _ = Motion.EnterAsync(this, 0, Motion.Far, Motion.Screen);
        }
    }
}
