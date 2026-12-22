using System.Diagnostics;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Render;

/// <summary>
/// Pasada de robustez: abre un .docx, lo pagina y lo edita como lo haría alguien en la app (escribir, borrar, dar
/// formato, copiar y pegar, listas, deshacer y rehacer, al principio, en medio y al final), lo guarda y lo vuelve a
/// abrir. Cualquier excepción es un fallo; también que al deshacerlo todo no vuelva al documento del principio.
/// </summary>
public static class EditSession
{
    /// <summary>Lo que salió mal, o <c>null</c> si todo fue bien.</summary>
    public static string? Run(byte[] package)
    {
        var step = "abrir";
        try
        {
            var document = DocxFile.Load(new MemoryStream(package));
            step = "paginar";
            _ = PageLayout.Paginate(document);

            var editor = new DocumentEditor(document);
            var original = editor.Whole;
            var steps = 0;
            void Do(string name, Action action)
            {
                step = name;
                action();
                steps++;
            }

            Do("ir al final y escribir", () =>
            {
                editor.MoveToDocumentEdge(end: true, extend: false);
                editor.Type(" Texto añadido al final.");
                editor.Enter();
                editor.Type("Párrafo nuevo con ñ y acentos: áéíóú.");
            });
            Do("ir al principio y escribir", () =>
            {
                editor.MoveToDocumentEdge(end: false, extend: false);
                editor.Type("Inicio. ");
            });
            Do("bajar y dar formato", () =>
            {
                for (var i = 0; i < 5; i++)
                {
                    editor.MoveVertical(1, extend: false);
                }

                editor.MoveHorizontal(1, extend: false, word: true);
                editor.MoveHorizontal(1, extend: true, word: true);
                editor.ToggleFormat(FormatToggle.Bold);
                editor.ToggleFormat(FormatToggle.Italic);
            });
            Do("copiar y pegar", () =>
            {
                if (editor.SelectedClipping() is { } clipping)
                {
                    editor.MoveToLineEdge(end: true, extend: false);
                    editor.Paste(clipping);
                }
            });
            Do("partir y unir párrafos", () =>
            {
                editor.Enter();
                editor.Backspace();
                editor.MoveHorizontal(-3, extend: false);
                editor.DeleteForward();
            });
            Do("lista", () =>
            {
                editor.ToggleList(numbered: true);
                editor.ToggleList(numbered: true);
            });
            Do("seleccionar todo y dar formato", () =>
            {
                editor.SelectAll();
                editor.ToggleFormat(FormatToggle.Underline);
                editor.ToggleFormat(FormatToggle.Underline);
                editor.MoveToDocumentEdge(end: true, extend: false);
            });

            step = "paginar lo editado";
            _ = PageLayout.Paginate(editor.Whole);
            step = "guardar lo editado";
            var edited = Save(editor.Whole);
            step = "abrir lo guardado";
            var reopened = DocxFile.Load(new MemoryStream(edited));
            step = "paginar lo guardado";
            _ = PageLayout.Paginate(reopened);
            // El final puede estar en una tabla o un cuadro: se busca en todos los párrafos.
            if (!reopened.AllParagraphs().Any(p => reopened.ParagraphAt(p).PlainText.Contains("Párrafo nuevo con ñ", StringComparison.Ordinal)))
            {
                return "lo escrito no está en lo guardado";
            }

            step = "deshacer todo";
            for (var i = 0; i < 1000 && editor.CanUndo; i++)
            {
                editor.Undo();
            }

            if (!ReferenceEquals(editor.Whole, original) && Save(editor.Whole) is var undone && !Same(undone, Save(original)))
            {
                return "deshacer todo no vuelve al documento del principio";
            }

            step = "rehacer todo";
            for (var i = 0; i < 1000 && editor.CanRedo; i++)
            {
                editor.Redo();
            }

            Debug.Assert(steps > 0);
            return null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return $"al {step}: {exception.GetType().Name}: {exception.Message}";
        }
    }

    private static byte[] Save(Document document)
    {
        using var output = new MemoryStream();
        DocxFile.Save(document, output);
        return output.ToArray();
    }

    /// <summary>Los dos paquetes tienen las mismas partes con los mismos bytes (sin mirar las fechas del zip).</summary>
    private static bool Same(byte[] a, byte[] b)
    {
        using var first = new System.IO.Compression.ZipArchive(new MemoryStream(a));
        using var second = new System.IO.Compression.ZipArchive(new MemoryStream(b));
        var parts = second.Entries.ToDictionary(e => e.FullName, StringComparer.Ordinal);
        return first.Entries.Count == parts.Count && first.Entries.All(e => parts.TryGetValue(e.FullName, out var other) && Bytes(e).AsSpan().SequenceEqual(Bytes(other)));
    }

    private static byte[] Bytes(System.IO.Compression.ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
