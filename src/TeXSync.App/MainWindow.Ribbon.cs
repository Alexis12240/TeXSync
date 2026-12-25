using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Cómo se ve la cinta.</summary>
internal enum RibbonMode
{
    /// <summary>Todos los grupos, siempre visibles.</summary>
    Full,

    /// <summary>Lo más usado, en una sola fila.</summary>
    Line,

    /// <summary>Solo las pestañas: al tocar una, sus grupos flotan sobre la hoja.</summary>
    Tabs,

    /// <summary>Nada, hasta que se llama.</summary>
    Hidden,
}

/// <summary>Las cuatro formas de la cinta y las pestañas de cada formato.</summary>
public sealed partial class MainWindow
{
    /// <summary>Lo que ocupa la cinta completa debajo de sus pestañas, para que flote sin empujar la hoja.</summary>
    private const double PanelHeight = 114;

    private static readonly (RibbonMode Mode, string Icon, string Name, string Detail)[] RibbonModes =
    [
        (RibbonMode.Full, "\ue8f0", "Completa", "Todos los grupos, siempre visibles"),
        (RibbonMode.Line, "\ue9f7", "Una línea", "Lo más usado, en poco espacio"),
        (RibbonMode.Tabs, "\ue5d6", "Solo pestañas", "Flota al tocar una pestaña"),
        (RibbonMode.Hidden, "\ue5d0", "Oculta", "Solo queda la hoja"),
    ];

    private RibbonMode _ribbonMode;

    /// <summary>La cinta recogida está abierta sobre la hoja.</summary>
    private bool _ribbonOpen;

    private void BuildRibbon()
    {
        var menu = new LiveMenu { Fill = items => items.AddRange(RibbonModes.Select(RibbonChoice)), Placement = PlacementMode.BottomEdgeAlignedRight };
        RibbonModeButton.Flyout = menu;
        RibbonViewButton.Flyout = new LiveMenu { Fill = menu.Fill, Placement = PlacementMode.BottomEdgeAlignedLeft };
        Ribbon.SelectionChanged += (_, e) =>
        {
            // Las listas de dentro de la cinta también avisan por aquí.
            if (ReferenceEquals(e.Source, Ribbon))
            {
                if (Ribbon.SelectedItem == HomeTab && StyleGallery.Children.Count == 0)
                {
                    // Un .tex no la enseña al abrir: hasta ahora no se sabía cuántos estilos caben.
                    Ribbon.UpdateLayout();
                    FitStyleGallery();
                }

                _ = Motion.EnterAsync(Ribbon.SelectedContent as Control, 10, 0, 240);
            }
        };
        ShowRibbonButton.Click += (_, _) => OpenRibbon(!_ribbonOpen);
        KeyBindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.F1, KeyModifiers.Control),
            Command = new Command(() => Settings.Ribbon = _ribbonMode is RibbonMode.Full or RibbonMode.Line ? RibbonMode.Tabs : RibbonMode.Full),
        });

        // Recogida, un clic en una pestaña la abre y otro la cierra.
        Ribbon.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (_ribbonMode is RibbonMode.Tabs or RibbonMode.Hidden && (e.Source as Control)?.FindTab() is { } tab)
            {
                OpenRibbon(!_ribbonOpen || !tab.IsSelected);
            }
        }, RoutingStrategies.Tunnel);
        Desk.AddHandler(PointerPressedEvent, (_, _) => OpenRibbon(false), RoutingStrategies.Tunnel, handledEventsToo: true);
        Desk.AddHandler(KeyDownEvent, (_, _) => OpenRibbon(false), RoutingStrategies.Tunnel);
        Ribbon.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _ribbonOpen)
            {
                OpenRibbon(false);
                FocusText();
                e.Handled = true;
            }
        };
        PresentStartButton.Click += (_, _) => Present(fromStart: true);
        PresentHereButton.Click += (_, _) => Present(fromStart: false);
        HideSlideButton.Click += (_, _) => Act(() => Pages.HideSlide(Pages.Document?.IsHidden(Pages.CaretPage - 1) != true));
        Strip.Follow(Pages);
    }

    private MenuItem RibbonChoice((RibbonMode Mode, string Icon, string Name, string Detail) choice)
    {
        var item = new MenuItem
        {
            Header = new StackPanel
            {
                Margin = new Thickness(0, 3),
                Children = { new TextBlock { Text = choice.Name }, new TextBlock { Classes = { "detail" }, Text = choice.Detail } },
            },
            ToggleType = MenuItemToggleType.Radio,
            IsChecked = _ribbonMode == choice.Mode,
        };
        item.Click += (_, _) => Settings.Ribbon = choice.Mode;
        return item;
    }

    /// <summary>Cambia la forma de la cinta de esta ventana; la de todas es <see cref="Settings.Ribbon"/>.</summary>
    internal void SetRibbon(RibbonMode mode)
    {
        _ribbonMode = mode;
        Ribbon.Classes.Set("line", mode == RibbonMode.Line);
        foreach (var tab in Ribbon.Items.OfType<TabItem>())
        {
            if (RibbonGroups.Of(tab) is { } groups)
            {
                groups.OneLine = mode == RibbonMode.Line;
            }
        }

        ShowRibbonButton.IsVisible = mode == RibbonMode.Hidden;
        _ribbonOpen = true;
        OpenRibbon(false);
        FitStyleGallery();
    }

    /// <summary>Abre sobre la hoja la cinta recogida, o la cierra. Si está siempre a la vista no hace nada.</summary>
    internal void OpenRibbon(bool open)
    {
        var floats = _ribbonMode is RibbonMode.Tabs or RibbonMode.Hidden;
        if (open == _ribbonOpen && floats)
        {
            return;
        }

        _ribbonOpen = open && floats;
        RibbonScale.IsVisible = _ribbonMode != RibbonMode.Hidden || _ribbonOpen;
        Ribbon.Classes.Set("closed", floats && !_ribbonOpen);
        RibbonScale.Margin = new Thickness(0, 0, 0, _ribbonOpen ? -(PanelHeight + (_ribbonMode == RibbonMode.Hidden ? 38 : 0)) * (Settings.Compact ? CompactScale : 1) : 0);
    }

    /// <summary>Las pestañas y los grupos que tienen sentido en el formato y en la vista de ahora.</summary>
    private void SyncRibbonTabs()
    {
        // Con los dos lados a la vista, la cinta es la del lado donde se trabaja: la del código o la de las páginas.
        var latex = IsLatex && Views.Mode != ViewMode.Preview && (_inCode || !OnScreen(Pages));
        var slides = Pages.HasSlides;
        Ribbon.Classes.Set("latex", latex || (IsLatex && Views.Mode == ViewMode.Preview));
        Ribbon.Classes.Set("slides", slides);
        var pdf = _pdf is not null;
        Ribbon.Classes.Set("pdf", pdf);
        foreach (var tab in _pdfTabs)
        {
            tab.IsVisible = pdf;
        }

        LatexHomeTab.IsVisible = latex && !pdf;
        HomeTab.IsVisible = !latex && !pdf;
        InsertTab.IsVisible = LayoutTab.IsVisible = ReviewTab.IsVisible = ShowGroup.IsVisible = ShowSeparator.IsVisible = ViewsGroup.IsVisible = ViewsSeparator.IsVisible = !pdf;
        ReferencesTab.IsVisible = !slides && !pdf;
        StyleGroup.IsVisible = StyleSeparator.IsVisible = !slides;
        PresentTab.IsVisible = slides;
        LayoutTab.Header = IsLatex ? "Documento" : slides ? "Diseño" : "Disposición";
        ProblemsGroup.IsVisible = ProblemsSeparator.IsVisible = ClassGroup.IsVisible = ClassSeparator.IsVisible = MathGroup.IsVisible = MathSeparator.IsVisible = latex;
        if (Ribbon.SelectedItem is TabItem { IsVisible: false })
        {
            Ribbon.SelectedItem = pdf ? _pdfTabs[0] : latex ? LatexHomeTab : HomeTab;
        }
    }

    private void SyncSlideStrip()
    {
        Strip.IsVisible = Pages.HasSlides && Views.Mode != ViewMode.Preview && !IsLatex;
        Strip.Refresh();
    }
}

file static class Tabs
{
    /// <summary>La pestaña que se ha tocado; <c>null</c> si fue otra cosa, como un botón de sus grupos.</summary>
    public static TabItem? FindTab(this Control control)
    {
        for (var at = control; at is not null; at = at.Parent as Control ?? (at.TemplatedParent as Control))
        {
            if (at is TabItem tab)
            {
                return tab;
            }

            if (at is Avalonia.Controls.Border { Classes: var classes } && classes.Contains("panel"))
            {
                return null;
            }
        }

        return null;
    }
}
