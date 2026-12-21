using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>Lo elegido en el cuadro Insertar vínculo; <see cref="Target"/> <c>null</c> quita el vínculo.</summary>
internal sealed record LinkChoice(string? Text, string? Target);

/// <summary>
/// Cuadro Insertar vínculo (Ctrl+K), como el de Word: el texto que se muestra y a dónde lleva, una dirección o un
/// marcador del documento. Devuelve <c>null</c> si se cancela.
/// </summary>
public sealed partial class LinkDialog : Window
{
    public LinkDialog()
        : this(string.Empty, string.Empty, true, [], false)
    {
    }

    /// <param name="places">Marcadores del documento a los que se puede llevar.</param>
    /// <param name="existing">Se edita un vínculo que ya existe: se puede quitar.</param>
    internal LinkDialog(string text, string target, bool textEditable, IReadOnlyList<string> places, bool existing)
    {
        InitializeComponent();
        Display.Text = text;
        Display.IsEnabled = textEditable;
        Address.Text = target.StartsWith('#') ? string.Empty : target;
        Places.ItemsSource = places;
        Places.IsVisible = PlacesLabel.IsVisible = places.Count > 0;
        if (target.StartsWith('#'))
        {
            Places.SelectedItem = places.FirstOrDefault(p => p == target[1..]);
        }

        Places.SelectionChanged += (_, _) =>
        {
            if (Places.SelectedItem is not null)
            {
                Address.Text = string.Empty;
            }
        };
        Address.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(Address.Text))
            {
                Places.SelectedItem = null;
            }
        };

        RemoveButton.IsVisible = existing;
        RemoveButton.Click += (_, _) => Close(new LinkChoice(null, null));
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(null);
        Opened += (_, _) => (string.IsNullOrEmpty(text) || !textEditable ? Address : Display).Focus();
    }

    private void Accept()
    {
        var target = Places.SelectedItem is string place ? "#" + place : Normalize(Address.Text);
        if (target is null)
        {
            Address.Focus();
            return;
        }

        Close(new LinkChoice(Display.IsEnabled ? Display.Text : null, target));
    }

    /// <summary>
    /// Completa la dirección como Word: <c>www.ejemplo.com</c> lleva <c>http://</c> delante y una dirección de correo,
    /// <c>mailto:</c>.
    /// </summary>
    internal static string? Normalize(string? address)
    {
        address = address?.Trim();
        if (string.IsNullOrEmpty(address))
        {
            return null;
        }

        if (address.Contains("://", StringComparison.Ordinal) || address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || address.StartsWith('#'))
        {
            return address;
        }

        if (address.Contains('@') && !address.Contains('/') && !address.Contains(' '))
        {
            return "mailto:" + address;
        }

        return address.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "http://" + address : address;
    }
}
