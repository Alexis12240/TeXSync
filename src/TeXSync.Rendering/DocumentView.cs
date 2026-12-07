using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Muestra un documento como páginas de papel a tamaño real, una debajo de otra. Solo se crean los controles
/// de las páginas visibles, así que un documento de mil páginas se desplaza con fluidez.
/// </summary>
public sealed class DocumentView : UserControl
{
    private static readonly BoxShadows PaperShadow = BoxShadows.Parse("0 2 8 0 #40000000");

    private readonly ItemsControl _pages;
    private Document? _document;

    public DocumentView()
    {
        _pages = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel { Margin = new Thickness(0, 24) }),
            ItemTemplate = new FuncDataTemplate<LaidOutPage>((page, _) => new Avalonia.Controls.Border
            {
                Margin = new Thickness(0, 0, 0, 24),
                HorizontalAlignment = HorizontalAlignment.Center,
                BoxShadow = PaperShadow,
                Child = new PageView(page),
            }),
        };
        Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xEC));
        Content = new ScrollViewer { Content = _pages, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    }

    /// <summary>Documento mostrado. Al asignarlo se vuelve a paginar.</summary>
    public Document? Document
    {
        get => _document;
        set
        {
            _document = value;
            var pages = value is null ? [] : PageLayout.Paginate(value);
            PageCount = pages.Length;
            _pages.ItemsSource = pages;
        }
    }

    /// <summary>Número de páginas del documento mostrado.</summary>
    public int PageCount { get; private set; }
}

/// <summary>Una hoja: fondo blanco del tamaño de la página y lo que la maquetación colocó en ella.</summary>
internal sealed class PageView : Control
{
    private readonly LaidOutPage _page;

    public PageView(LaidOutPage page)
    {
        _page = page;
        Width = page.Size.Width;
        Height = page.Size.Height;
        ClipToBounds = true;
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(_page.Size));
        foreach (var item in _page.Items)
        {
            item.Draw(context);
        }
    }
}
