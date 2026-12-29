# Recorte de imágenes y páginas de un PDF con marco: cómo continuar

Rama `recortar-y-pdf-con-marco`, sobre `preliminar-17`. El porqué de cada decisión está en la [ADR-0049](../adr/ADR-0049-recorte-marco-y-paginas-de-pdf.md).

## Qué hace

- **Recortar** (Formato de imagen › Recortar, o el clic derecho): se arrastran los bordes y las esquinas como en Word; arrastrar por dentro mueve la imagen bajo el recorte. Esc, Entrar o un clic fuera terminan. Cada arrastre se deshace aparte y **Mostrar entera** quita el recorte.
- **Marco**: cinco para elegir. Es el contorno y la sombra de la propia imagen.
- **Insertar › PDF**: se eligen las páginas, el marco y el texto que dice de dónde salen. También desde el panel Archivos, con un PDF de la misma carpeta.
- Todo se guarda y se vuelve a leer en Word, PowerPoint y LaTeX. La página que pasa por Word vuelve a ser un PDF al llevarla a LaTeX.

De paso arregla dos fallos que ya estaban: en PowerPoint, mover y repintar un objeto en la misma sesión hacía fallar el guardado; y en un `.tex` que ya existía, una imagen detrás o delante del texto dejaba de compilar.

## Dónde está

| Parte | Archivos |
|---|---|
| Marcos, recorte e inserción en el modelo | `src/TeXSync.Model/Editing.Pictures.cs`, `PagePdf.cs`, `Png.cs` |
| Arrastres y dibujo del recorte | `src/TeXSync.Rendering/DocumentEditor.Pictures.cs`, `DocumentView.cs` (`DrawCrop`) |
| Páginas de un PDF abierto | `src/TeXSync.Rendering/PdfSheets.cs` |
| Botones y ventana de páginas | `src/TeXSync.App/MainWindow.Picture.cs`, `PdfPagesDialog.axaml` |
| Word | `src/TeXSync.Formats.Docx/Shapes.cs` (`Reframe`), `Drawings.cs` |
| PowerPoint | `src/TeXSync.Formats.Pptx/SlideWriter.cs`, `TextEdits.cs` |
| LaTeX | `src/TeXSync.Formats.Latex/LatexWriter.cs` (`Framed`), `LatexReader.Inlines.cs`, `LatexSourceWriter.cs` (`Picture`) |
| Pruebas | `tests/TeXSync.Tests/PictureEditingTests.cs` |

## Compilar y probar

Con el SDK de .NET 10 que pide `global.json`, desde la raíz:

```text
dotnet build -c Release
dotnet run --project src/TeXSync.App -c Release
dotnet test
dotnet run --project tests/TeXSync.Tests -c Release -- -class TeXSync.Tests.PictureEditingTests
```

La última corre solo las pruebas de esta rama. Para no tocar los ajustes de un TeXSync ya instalado, abre la app con la variable `TEXSYNC_DATOS` puesta en otra carpeta.

En Linux, las 12 pruebas de la rama pasan. De la suite completa fallan 45 y son las mismas que en `preliminar-17` sin estos cambios. En Windows no se ha corrido.

## Falta

1. Probarlo en Windows: la ventana para elegir el PDF, la pantalla al 125 % y al 150 %, y toda la suite.
2. Abrir en Word y PowerPoint de verdad un archivo con recorte, marco y una página de PDF. Hasta ahora se abrieron con LibreOffice, y el LaTeX se compiló con pdfLaTeX.
3. Dos páginas lado a lado en una diapositiva salen una bajo otra en LaTeX y pueden no caber.
4. La sombra del marco no pasa a LaTeX, y `\includepdf` se conserva como código, sin verse.

Para probar a mano: abre un Word con una foto, recórtala, ponle un marco, inserta dos páginas de un PDF, guarda, cierra y vuelve a abrir; luego exporta a LaTeX y compila.
