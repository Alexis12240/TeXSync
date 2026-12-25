using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace TeXSync.Rendering;

/// <summary>Las hojas de un documento colocadas por <see cref="SheetRows"/>. Solo se crean las que se ven y las de al lado.</summary>
internal sealed class SheetsPanel(DocumentView view) : VirtualizingPanel
{
    private const int Many = 4;

    private readonly SortedDictionary<int, Control> _shown = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        var rows = view.Rows;
        var port = view.Viewport;
        if (rows.Count == 0 || rows.Count != Items.Count)
        {
            Keep(0, -1);
            return default;
        }

        // Media ventana más por cada lado: al desplazarse ya están.
        var margin = port.Height / 2;
        var (first, last) = rows.Between(port.Y - margin, port.Bottom + margin);
        Keep(first, last);
        for (var i = first; i <= last; i++)
        {
            var sheet = Realize(i);

            // Con muchas a la vez, desplazarse no vuelve a dibujar cada letra de cada una.
            if (rows.Columns < Many)
            {
                sheet.CacheMode = null;
            }
            else if (sheet.CacheMode is null)
            {
                sheet.CacheMode = new BitmapCache { RenderAtScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1, SnapsToDevicePixels = true };
            }

            sheet.Measure(Size.Infinity);
        }

        return new Size(Math.Max(rows.Extent.Width, port.Width), rows.Extent.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, sheet) in _shown)
        {
            if (index < view.Rows.Count)
            {
                sheet.Arrange(view.Rows.Place(index, finalSize.Width));
            }
        }

        return finalSize;
    }

    /// <summary>Quita las hojas que ya no hacen falta.</summary>
    private void Keep(int first, int last)
    {
        foreach (var index in _shown.Keys.Where(i => i < first || i > last).ToList())
        {
            Remove(index);
        }
    }

    private void Remove(int index)
    {
        var sheet = _shown[index];
        _shown.Remove(index);
        ItemContainerGenerator!.ClearItemContainer(sheet);
        RemoveInternalChild(sheet);
    }

    private Control Realize(int index)
    {
        if (_shown.TryGetValue(index, out var shown))
        {
            return shown;
        }

        var (item, generator) = (Items[index], ItemContainerGenerator!);
        generator.NeedsContainer(item, index, out var key);
        var sheet = generator.CreateContainer(item, index, key);
        generator.PrepareItemContainer(sheet, item, index);
        AddInternalChild(sheet);
        generator.ItemContainerPrepared(sheet, item, index);
        return _shown[index] = sheet;
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        // Las páginas solo se añaden y se quitan por el final.
        Keep(0, items.Count - 1);
        if (e.Action is NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Move)
        {
            Keep(0, -1);
        }

        InvalidateMeasure();
    }

    protected override Control? ScrollIntoView(int index)
    {
        if (index < 0 || index >= view.Rows.Count)
        {
            return null;
        }

        if (!_shown.ContainsKey(index))
        {
            view.ShowPlace(view.Rows.Place(index, Bounds.Width));
        }

        if (_shown.TryGetValue(index, out var sheet))
        {
            sheet.BringIntoView();
            return sheet;
        }

        return null;
    }

    protected override Control? ContainerFromIndex(int index) => _shown.GetValueOrDefault(index);

    protected override int IndexFromContainer(Control container)
    {
        foreach (var (index, sheet) in _shown)
        {
            if (ReferenceEquals(sheet, container))
            {
                return index;
            }
        }

        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers() => _shown.Values;

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap) => null;
}
