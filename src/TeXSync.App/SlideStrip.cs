using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>Las diapositivas en pequeño, a la izquierda: se ve en cuál se está y un clic lleva a otra.</summary>
internal sealed class SlideStrip : UserControl
{
    private readonly ObservableCollection<Item> _items = [];
    private readonly ListBox _list;
    private DocumentView? _view;
    private bool _syncing;

    /// <summary>Una diapositiva de la lista; su hoja se cambia cuando cambia la diapositiva.</summary>
    private sealed class Item(int number) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public int Number { get; } = number;

        public PrintSheet? Sheet
        {
            get;
            set
            {
                field = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Sheet)));
            }
        }
    }

    public SlideStrip()
    {
        _list = new ListBox
        {
            Classes = { "slides" },
            ItemsSource = _items,
            Background = Brushes.Transparent,
            ItemTemplate = new FuncDataTemplate<Item>((item, _) => item is null ? null : Thumbnail(item)),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _list.SelectedIndex >= 0)
            {
                _view?.GoToSlide(_list.SelectedIndex);
            }
        };
        Content = _list;
    }

    /// <summary>Sigue las diapositivas de <paramref name="view"/>.</summary>
    public void Follow(DocumentView view)
    {
        _view = view;
        view.DocumentChanged += (_, _) => Refresh();
        view.SelectionChanged += (_, _) => ShowCurrent();
        view.ShownPageChanged += (_, _) => ShowCurrent();
    }

    public void Refresh()
    {
        if (!IsVisible || _view is null)
        {
            return;
        }

        _syncing = true;
        while (_items.Count > _view.PageCount)
        {
            _items.RemoveAt(_items.Count - 1);
        }

        for (var i = 0; i < _view.PageCount; i++)
        {
            if (i == _items.Count)
            {
                _items.Add(new Item(i + 1));
            }

            if (!_view.IsCurrent(_items[i].Sheet, i))
            {
                _items[i].Sheet = _view.SheetOf(i);
            }
        }

        _syncing = false;
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        if (!IsVisible || _view is null || _view.ShownPage < 1 || _view.ShownPage > _items.Count)
        {
            return;
        }

        _syncing = true;
        _list.SelectedIndex = _view.ShownPage - 1;
        _list.ScrollIntoView(_list.SelectedIndex);
        _syncing = false;
    }

    private static StackPanel Thumbnail(Item item)
    {
        var sheet = new SheetPreview { FillsWidth = true, ClipToBounds = true, Sheet = item.Sheet };
        item.PropertyChanged += (_, _) => sheet.Sheet = item.Sheet;
        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new Border { Classes = { "thumb" }, Child = sheet },
                new TextBlock { Classes = { "detail" }, Text = item.Number.ToString(System.Globalization.CultureInfo.CurrentCulture), HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
    }
}
