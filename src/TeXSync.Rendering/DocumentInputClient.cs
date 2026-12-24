using Avalonia;
using Avalonia.Input.TextInput;

namespace TeXSync.Rendering;

/// <summary>
/// Puente con el método de entrada del sistema (IME: japonés, chino, coreano, acentos compuestos...). Le indica
/// dónde está el cursor para colocar la ventana de candidatos y recibe el texto en composición, que la vista
/// dibuja subrayado en el cursor. El texto confirmado llega como entrada de texto normal.
/// </summary>
internal sealed class DocumentInputClient(DocumentView view) : TextInputMethodClient
{
    public override Visual TextViewVisual => view;

    public override bool SupportsPreedit => true;

    public override bool SupportsSurroundingText => false;

    public override string SurroundingText => string.Empty;

    public override Rect CursorRectangle => view.CaretRectangle() ?? default;

    public override TextSelection Selection { get; set; }

    /// <summary>Avisa al método de entrada de que el cursor se movió (para mover su ventana de candidatos).</summary>
    public void CaretMoved() => RaiseCursorRectangleChanged();

    public override void SetPreeditText(string? preeditText) => SetPreeditText(preeditText, null);

    public override void SetPreeditText(string? preeditText, int? cursorPos) => view.Preedit = preeditText ?? string.Empty;
}
