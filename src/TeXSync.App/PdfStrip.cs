using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Rendering;
using Image = Avalonia.Controls.Image;

namespace TeXSync.App;

/// <summary>Las páginas de un PDF en pequeño, a la izquierda: la elegida es la que giran, mueven o eliminan los botones de Páginas.</summary>
internal sealed class PdfStrip : UserControl
{
    private const double PageWidth = 118;

    private readonly ObservableCollection<int> _items = [];
    private readonly ListBox _list;
    private readonly PdfView _view;
    private bool _syncing;

    /// <summary>Las páginas que se ven en la lista, para volver a dibujar las que cambien.</summary>
    private readonly Dictionary<int, (Image Picture, int Stamp)> _shown = [];

    public PdfStrip(PdfView view)
    {
        _view = view;
        _list = new ListBox
        {
            Classes = { "slides", "pdf" },
            ItemsSource = _items,
            Background = Brushes.Transparent,
            ItemTemplate = new FuncDataTemplate<int>((page, _) => page < 1 || page > _view.PageCount ? null : Thumbnail(page)),
        };
        AutomationProperties.SetName(_list, "Páginas");
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _list.SelectedIndex >= 0)
            {
                _view.GoToPage(_list.SelectedIndex + 1);
            }
        };
        view.Changed += Refresh;
        view.ShownPageChanged += ShowCurrent;
        Content = _list;
        Refresh();
    }

    private void Refresh()
    {
        _syncing = true;
        if (_items.Count != _view.PageCount)
        {
            // Cada número es ahora el de otra página.
            _items.Clear();
            _shown.Clear();
            foreach (var page in Enumerable.Range(1, _view.PageCount))
            {
                _items.Add(page);
            }
        }

        foreach (var (page, (picture, stamp)) in _shown.ToList())
        {
            if (stamp != _view.StampOf(page))
            {
                Draw(page, picture);
            }
        }

        _syncing = false;
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        _syncing = true;
        _list.SelectedIndex = _view.ShownPage - 1;
        _list.ScrollIntoView(_list.SelectedIndex);
        _syncing = false;
    }

    private async void Draw(int page, Image picture)
    {
        _shown[page] = (picture, _view.StampOf(page));
        picture.Height = PageWidth * _view.RatioOf(page);
        var drawn = await _view.ThumbnailAsync(page, PageWidth);
        if (_shown.TryGetValue(page, out var now) && now.Picture == picture)
        {
            picture.Source = drawn;
        }
    }

    private StackPanel Thumbnail(int page)
    {
        var picture = new Image { Width = PageWidth, Stretch = Stretch.Fill };
        Draw(page, picture);
        picture.DetachedFromVisualTree += (_, _) =>
        {
            if (_shown.TryGetValue(page, out var now) && now.Picture == picture)
            {
                _shown.Remove(page);
            }
        };
        var item = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new Border { Classes = { "thumb" }, HorizontalAlignment = HorizontalAlignment.Center, Background = Brushes.White, Child = picture },
                new TextBlock { Classes = { "detail" }, Text = page.ToString(CultureInfo.CurrentCulture), HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
        AutomationProperties.SetName(item, $"Página {page}");
        return item;
    }
}
