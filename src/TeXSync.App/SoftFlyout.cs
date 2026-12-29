using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace TeXSync.App;

/// <summary>
/// Un menú o un cuadro flotante que entra y se va poco a poco, con su recuadro. Lo elegido se hace al momento: mientras se va ya no
/// recibe clics ni tiene el teclado, y si se vuelve a pedir, da la vuelta desde donde se ve.
/// </summary>
internal class SoftFlyout : Flyout
{
    private bool _leaving;
    private bool _leaves;

    protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
    {
        if (_leaving)
        {
            HideNow(); // Con otro contenido o en otro sitio: el de antes ya no pinta nada.
        }

        var shown = base.ShowAtCore(placementTarget, showAtPointer);
        if (shown && Popup.Child is { } card)
        {
            card.IsHitTestVisible = true;
            _ = Motion.EnterAsync(card, 0, Popup.Placement is PlacementMode.Top or PlacementMode.TopEdgeAlignedLeft ? Motion.Near : -Motion.Near, Motion.Menu);
        }

        return shown;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _leaves || _leaving || !Motion.Enabled || Popup.Child is not { } card || TopLevel.GetTopLevel(Target) is not { IsVisible: true })
        {
            return;
        }

        e.Cancel = true;
        _ = LeaveAsync(card);
    }

    /// <summary>Se cierra ya, sin deshacerse: su contenido se necesita en otro sitio.</summary>
    public void HideNow()
    {
        _leaves = true;
        Hide();
        _leaves = false;
    }

    private async Task LeaveAsync(Control card)
    {
        _leaving = true;
        var passed = OverlayDismissEventPassThrough;
        OverlayDismissEventPassThrough = Popup.OverlayDismissEventPassThrough = true; // El siguiente clic ya es para lo de debajo.
        card.IsHitTestVisible = false;
        if (card.IsKeyboardFocusWithin)
        {
            FocusBehind();
        }

        await Motion.LeaveAsync(card, 0, Motion.Brief);
        OverlayDismissEventPassThrough = passed;
        if (_leaving)
        {
            HideNow();
        }
    }

    protected override void OnClosed()
    {
        _leaving = false;
        base.OnClosed();
    }

    /// <summary>El teclado vuelve a donde se abrió, como al cerrarse del todo.</summary>
    private void FocusBehind()
    {
        for (var at = Target as Visual; at is not null; at = at.GetVisualParent())
        {
            if (at is InputElement { Focusable: true, IsEffectivelyEnabled: true, IsEffectivelyVisible: true } able)
            {
                able.Focus();
                return;
            }
        }
    }
}
