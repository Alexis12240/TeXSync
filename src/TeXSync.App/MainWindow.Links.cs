using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Input;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Vínculos: Insertar › Vínculo (Ctrl+K), el menú contextual y abrir direcciones con Ctrl+clic.</summary>
public sealed partial class MainWindow
{
    private void BuildLinkControls()
    {
        LinkButton.Click += (_, _) => EditLink();
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.K, KeyModifiers.Control), Command = new Command(EditLink) });
        Pages.OpenAddress = OpenAddress;
    }

    /// <summary>Opciones de vínculo del menú contextual: editar, abrir y quitar el del cursor, o crear uno.</summary>
    private IEnumerable<object> LinkMenuItems()
    {
        if (Pages.LinkAtCaret() is not { } target)
        {
            yield return Wire(Item("\ue157", "Vínculo...", null, EditLink));
            yield break;
        }

        yield return Wire(Item("\ue157", "Editar vínculo...", null, EditLink));
        yield return Wire(Item("\ue89e", "Abrir vínculo", null, () => Pages.FollowLink(target)));
        yield return Wire(Item("\ue16f", "Quitar vínculo", null, Pages.RemoveLink));
    }

    private async void EditLink()
    {
        if (Pages.Document is not { } document || Pages.LinkDraft() is not var (text, target, editable))
        {
            return;
        }

        var dialog = new LinkDialog(text, target, editable, Bookmarks(document), existing: target.Length > 0);
        if (await dialog.ShowDialog<LinkChoice?>(this) is not { } choice)
        {
            Pages.Focus();
            return;
        }

        Act(() =>
        {
            if (choice.Target is null)
            {
                Pages.RemoveLink();
            }
            else
            {
                Pages.SetLink(choice.Text, choice.Target);
            }
        });
        Pages.Focus();
    }

    /// <summary>Marcadores visibles del documento: los que empiezan por <c>_</c> los pone Word para sí.</summary>
    private static List<string> Bookmarks(Document document) =>
    [
        .. document.Paragraphs()
            .SelectMany(path => document.ParagraphAt(path).Inlines.OfType<Bookmark>())
            .Where(b => !b.IsEnd && !b.Name.StartsWith('_'))
            .Select(b => b.Name)
            .Distinct(StringComparer.Ordinal),
    ];

    /// <summary>
    /// Abre la dirección de un vínculo con el programa del sistema. Solo páginas web y correo: un vínculo a un archivo o
    /// a otro protocolo podría ejecutar algo del equipo, y el documento puede venir de cualquiera.
    /// </summary>
    private void OpenAddress(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto"))
        {
            Status.Text = $"Por seguridad, TeXSync solo abre páginas web y direcciones de correo: {address}";
            return;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception exception)
        {
            Status.Text = $"No se pudo abrir el vínculo: {exception.Message}";
        }
    }
}
