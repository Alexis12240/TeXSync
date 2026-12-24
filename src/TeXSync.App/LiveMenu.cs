using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>
/// Menú que se llena cada vez que se abre, para mostrar el estado del momento. Lo hace antes de abrirse: lo que se
/// cambia en <c>Opening</c> ya no llega a la lista que se ve, y el menú sale vacío.
/// </summary>
internal sealed class LiveMenu : MenuFlyout
{
    /// <summary>Pone en la lista las opciones de ahora.</summary>
    public required Action<List<Control>> Fill { get; init; }

    protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
    {
        List<Control> items = [];
        Fill(items);
        ItemsSource = items;
        return base.ShowAtCore(placementTarget, showAtPointer);
    }
}
