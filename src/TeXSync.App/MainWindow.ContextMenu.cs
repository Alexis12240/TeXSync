using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Menú contextual del documento (clic derecho o tecla Menú), como en Word: portapapeles, Fuente y Párrafo y, con
/// el cursor en una tabla, sus opciones de filas, columnas y celdas. Se rehace al abrirse, según dónde está el cursor.
/// </summary>
public sealed partial class MainWindow
{
    private void BuildContextMenu()
    {
        var menu = new MenuFlyout { Placement = PlacementMode.Pointer };
        menu.Opening += (_, _) => FillContextMenu(menu);
        Pages.ContextFlyout = menu;
    }

    private void FillContextMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        var selected = Pages.HasSelection;
        var items = new List<object>
        {
            Wire(Item("", "Cortar", null, selected ? () => _ = Pages.CutAsync() : null)),
            Wire(Item("", "Copiar", null, selected ? () => _ = Pages.CopyAsync() : null)),
            Wire(Item("", "Pegar", null, () => _ = Pages.PasteAsync())),
            Wire(Item("", "Pegar solo texto", null, () => _ = Pages.PasteAsync(textOnly: true))),
            new Separator(),
            Item("", "Fuente...", null, null), // El cuadro Fuente aún no existe.
            Wire(Item("", "Párrafo...", null, OpenParagraphDialog)),
        };
        items.Add(new Separator());
        items.AddRange(LinkMenuItems());
        items.AddRange(CommentMenuItems());

        if (Pages.InTable)
        {
            // Las opciones de pegado de tabla de Word, para celdas copiadas (sin ellas, pegan como siempre).
            var paste = Item("", "Opciones de pegado de tabla", null, () => { });
            foreach (var option in new[]
            {
                Item("", "Sobrescribir celdas", null, () => _ = Pages.PasteAsync(table: TablePaste.Overwrite)),
                Item("", "Anidar tabla", null, () => _ = Pages.PasteAsync(table: TablePaste.Nest)),
                Item("", "Insertar como filas nuevas", null, () => _ = Pages.PasteAsync(table: TablePaste.InsertRows)),
            })
            {
                paste.Items.Add(Wire(option));
            }

            items.Insert(4, paste);
            var insert = Item("", "Insertar", null, () => { });
            foreach (var option in new[]
            {
                Item("", "Insertar filas arriba", null, () => Pages.InsertRows(below: false)),
                Item("", "Insertar filas debajo", null, () => Pages.InsertRows(below: true)),
                Item("", "Insertar columnas a la izquierda", null, () => Pages.InsertColumns(right: false)),
                Item("", "Insertar columnas a la derecha", null, () => Pages.InsertColumns(right: true)),
            })
            {
                insert.Items.Add(Wire(option));
            }

            var delete = Item("", "Eliminar", null, () => { });
            foreach (var option in new[]
            {
                Item("", "Eliminar filas", null, Pages.DeleteRows),
                Item("", "Eliminar columnas", null, Pages.DeleteColumns),
                Item("", "Eliminar tabla", null, Pages.DeleteTable),
            })
            {
                delete.Items.Add(Wire(option));
            }

            items.Add(new Separator());
            items.Add(insert);
            items.Add(delete);
            items.Add(Wire(Item("", "Combinar celdas", null, Pages.CanMergeCells ? Pages.MergeCells : null)));
            items.Add(Wire(Item("", "Dividir celdas...", null, ShowSplitCells)));
            items.Add(Wire(Item("", "Seleccionar tabla", null, Pages.SelectTable)));
        }

        // Como en Word, una palabra mal escrita pone arriba sus sugerencias, Omitir todo y Agregar al diccionario.
        if (Pages.MisspellingAtCaret is ({ } word, var language))
        {
            var spelling = new List<object>();
            var suggestions = Spelling.Suggest(word, language);
            foreach (var suggestion in suggestions)
            {
                var choice = Item("", suggestion, null, () => Pages.ReplaceMisspelling(suggestion));
                choice.FontWeight = Avalonia.Media.FontWeight.SemiBold;
                spelling.Add(Wire(choice));
            }

            if (suggestions.Count == 0)
            {
                spelling.Add(Item("", "(Sin sugerencias)", null, null));
            }

            spelling.Add(Wire(Item("", "Omitir todo", null, () => Pages.IgnoreWord(word))));
            spelling.Add(Wire(Item("", "Agregar al diccionario", null, () =>
            {
                Spelling.Add(word);
                Pages.RecheckSpelling();
            })));
            spelling.Add(new Separator());
            items.InsertRange(0, spelling);
        }

        foreach (var item in items)
        {
            menu.Items.Add(item);
        }
    }

    /// <summary>Hace que una opción del menú contextual ejecute su orden (guardada en <see cref="MenuItem.Tag"/>).</summary>
    private MenuItem Wire(MenuItem item)
    {
        if (item.Tag is Action action)
        {
            item.Click += (_, _) => Act(action);
        }

        return item;
    }

    /// <summary>Dividir celdas desde el menú contextual: el mismo formulario que en Disposición, junto al puntero.</summary>
    private void ShowSplitCells()
    {
        var flyout = new Flyout { Placement = PlacementMode.Pointer };
        flyout.Content = SplitForm(flyout);
        flyout.ShowAt(Pages, showAtPointer: true);
    }
}
