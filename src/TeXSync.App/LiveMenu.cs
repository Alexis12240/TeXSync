using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>
/// Menú que se llena cada vez que se abre, para mostrar el estado del momento. Lo hace antes de abrirse, porque lo que
/// se cambia en <c>Opening</c> ya no llega a la lista que se ve, y siempre sobre la misma colección: si se le da otra
/// en <c>ItemsSource</c>, la lista ya creada no se entera y el menú sale vacío desde la segunda vez.
/// </summary>
internal sealed class LiveMenu : MenuFlyout
{
    /// <summary>Pone en la lista las opciones de ahora.</summary>
    public required Action<List<Control>> Fill { get; init; }

    protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
    {
        List<Control> items = [];
        Fill(items);
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        return base.ShowAtCore(placementTarget, showAtPointer);
    }
}
