using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Galería de estilos de Inicio, como la de Word: en la cinta van los que caben en la ventana y la flecha abre todos, con
/// la opción de crear uno.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Lo que ocupa cada muestra en la cinta, con su separación.</summary>
    private const double StyleCardWidth = 71;

    /// <summary>Muestras que se ven aunque no quepan todos los grupos.</summary>
    private const int FewestStyles = 4;

    private List<ParagraphStyle> _galleryStyles = [];

    private void BuildStyleGallery()
    {
        MoreStylesButton.Click += (_, _) => OpenStyleGallery();
        Ribbon.SizeChanged += (_, _) => FitStyleGallery();
    }

    private void FillStyleGallery(StyleSheet styles)
    {
        // El normal primero, como en Word, aunque el archivo no diga su orden.
        _galleryStyles = [.. styles.Gallery().OrderBy(s => s.Id != styles.DefaultParagraph.Id)];
        StyleGallery.Children.Clear();
        FitStyleGallery();
    }

    /// <summary>Pone en la cinta las muestras que caben junto a los demás grupos de Inicio.</summary>
    private void FitStyleGallery()
    {
        // Además de sus muestras, el grupo tiene la flecha y sus márgenes.
        const double rest = 40;
        if (RibbonGroups.Of(HomeTab) is not { } groups || groups.WidthWithout(StyleGroup) is not (> 0 and var width))
        {
            return;
        }

        var others = width + rest;
        var room = (int)((Ribbon.Bounds.Width - 24 - others) / StyleCardWidth);
        var count = Math.Min(Math.Max(room, FewestStyles), _galleryStyles.Count);
        if (count == StyleGallery.Children.Count)
        {
            return;
        }

        StyleGallery.Children.Clear();
        StyleGallery.Children.AddRange(_galleryStyles.Take(count).Select(s => StyleCard(s)));
        SyncStyleGallery();
        groups.Reopen(StyleGroup);
    }

    private void SyncStyleGallery()
    {
        MoreStylesButton.IsEnabled = Pages.Document is not null;
        foreach (var button in StyleGallery.Children.OfType<ToggleButton>())
        {
            button.IsChecked = Equals(button.Tag, Pages.CurrentParagraphStyle?.Id);
        }
    }

    /// <summary>Todos los estilos en una rejilla, bajo la flecha.</summary>
    private void OpenStyleGallery()
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        var grid = new WrapPanel { MaxWidth = 6 * (StyleCardWidth + 1), ItemSpacing = 4, LineSpacing = 4 };
        foreach (var style in _galleryStyles)
        {
            var card = StyleCard(style, flyout.Hide);
            card.IsChecked = Equals(style.Id, Pages.CurrentParagraphStyle?.Id);
            grid.Children.Add(card);
        }

        var create = new Button
        {
            Classes = { "ribbon", "small" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children = { new TextBlock { Classes = { "icon" }, Text = "\ue145" }, new TextBlock { Classes = { "text" }, Text = "Crear un estilo con el formato del cursor..." } },
            },
        };
        create.Click += (_, _) =>
        {
            flyout.Hide();
            CreateStyle();
        };
        flyout.Content = new ScrollViewer { MaxHeight = 420, Content = new StackPanel { Spacing = 8, Children = { grid, new Separator(), create } } };
        flyout.ShowAt(MoreStylesButton);
    }

    /// <summary>La muestra de un estilo: su nombre, escrito con él.</summary>
    private ToggleButton StyleCard(ParagraphStyle style, Action? chosen = null)
    {
        var name = StyleName(style);
        var sample = new TextBlock
        {
            Text = name,
            FontFamily = OfficeFonts.Family(Fonts.WithSubstitutes(style.FontFamily ?? Fonts.Default)),
            FontSize = Math.Clamp(style.FontSize, 12, 16),
            FontWeight = style.Bold ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (style.Color is { Length: 6 } color && Color.TryParse("#" + color, out var parsed))
        {
            sample.Foreground = new SolidColorBrush(parsed);
        }

        var button = new ToggleButton { Classes = { "ribbon", "style" }, Tag = style.Id, Content = sample };
        ToolTip.SetTip(button, name);
        button.Click += (_, _) =>
        {
            chosen?.Invoke();
            Act(() => Pages.SetStyle(style.Id));
        };
        var modify = new MenuItem { Header = "Modificar..." };
        modify.Click += (_, _) => ModifyStyle(style.Id);
        var update = new MenuItem { Header = $"Actualizar {name} para que coincida con la selección" };
        update.Click += (_, _) =>
        {
            Pages.SetStyle(style.Id);
            Act(Pages.UpdateStyleToMatchSelection);
            RefreshStyles();
        };
        button.ContextMenu = new ContextMenu { ItemsSource = new[] { update, modify } };
        return button;
    }
}
