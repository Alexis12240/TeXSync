using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>Lo elegido en el cuadro Insertar vínculo; <see cref="Target"/> <c>null</c> quita el vínculo.</summary>
internal sealed record LinkChoice(string? Text, string? Target);

/// <summary>
/// Cuadro Vínculo (Ctrl+K): a dónde lleva (una página, un correo o un marcador del documento), el texto que se ve y cómo
/// queda. Devuelve <c>null</c> si se cancela.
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
        Kind.Show([("Página web", Picture("\ue894")), ("Correo", Picture("\ue158")), ("Este documento", Picture("\ue866"))]);
        var mail = target.StartsWith(Mail, StringComparison.OrdinalIgnoreCase);
        Address.Text = target.StartsWith('#') ? string.Empty : mail ? target[Mail.Length..] : target;
        Places.ItemsSource = places;
        Places.SelectedItem = target.StartsWith('#') ? places.FirstOrDefault(p => p == target[1..]) : null;
        Places.IsVisible = places.Count > 0;
        NoPlaces.IsVisible = places.Count == 0;
        Kind.SelectedIndex = target.StartsWith('#') ? 2 : mail ? 1 : 0;
        Kind.SelectionChanged += (_, _) => ShowKind();
        Places.SelectionChanged += (_, _) => ShowLink();
        Places.DoubleTapped += (_, _) => Accept();
        Address.TextChanged += (_, _) => ShowLink();
        Display.TextChanged += (_, _) => ShowLink();
        ShowKind();

        RemoveButton.IsVisible = existing;
        RemoveButton.Click += (_, _) => Close(new LinkChoice(null, null));
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(null);
        Opened += (_, _) => (Kind.SelectedIndex == 2 ? Places : (Control)(string.IsNullOrEmpty(text) || !textEditable ? Address : Display)).Focus();
    }

    private const string Mail = "mailto:";

    private static Border Picture(string icon) => new()
    {
        Width = 120,
        Height = 44,
        Child = new TextBlock { Classes = { "icon" }, Text = icon, FontSize = 30, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
    };

    private void ShowKind()
    {
        AddressFields.IsVisible = Kind.SelectedIndex != 2;
        PlacesFields.IsVisible = Kind.SelectedIndex == 2;
        (AddressLabel.Text, Address.PlaceholderText) = Kind.SelectedIndex == 1 ? ("Dirección de correo", "nombre@ejemplo.com") : ("Dirección", "https://...");
        ShowLink();
    }

    /// <summary>A dónde lleva lo escrito; <c>null</c> si falta.</summary>
    internal string? Target => Kind.SelectedIndex switch
    {
        2 => Places.SelectedItem is string place ? "#" + place : null,
        1 when Normalize(Address.Text) is { } address => address.StartsWith(Mail, StringComparison.OrdinalIgnoreCase) ? address : Mail + address,
        _ => Normalize(Address.Text),
    };

    private void ShowLink()
    {
        var target = Target;
        OkButton.IsEnabled = target is not null;
        Shown.Text = !string.IsNullOrWhiteSpace(Display.Text) ? Display.Text : target is null ? "Texto del vínculo" : target.TrimStart('#');
        Leads.Text = target switch
        {
            null => Kind.SelectedIndex == 2 ? "Elige un lugar de la lista." : "Escribe la dirección.",
            ['#', .. var place] => $"Lleva a «{place}», en este documento",
            _ when target.StartsWith(Mail, StringComparison.OrdinalIgnoreCase) => $"Escribe un correo a {target[Mail.Length..]}",
            _ => $"Abre {target}",
        };
    }

    private void Accept()
    {
        if (Target is not { } target)
        {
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
