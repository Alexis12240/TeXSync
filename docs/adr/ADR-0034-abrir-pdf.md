# ADR-0034: Abrir un PDF como documento

- **Estado:** Vigente. Amplía la [ADR-0028](ADR-0028-figuras-en-pdf-con-pdfium.md) y la [ADR-0030](ADR-0030-exportar-a-pdf-e-imprimir.md).
- **Fecha:** 2026-12-22

## Contexto

TeXSync exportaba a PDF, pero no lo abría. Un PDF no guarda párrafos, títulos ni tablas: guarda letras y trazos en un sitio de la página. Para editarlo como los demás documentos hay que deducir esa estructura.

## Decisión

1. **El PDF se convierte en un documento del modelo**, y desde ahí se edita y se guarda en Word, PowerPoint o LaTeX. No se edita el PDF en su sitio.
2. **El PDF original no se sobrescribe.** El documento se abre sin archivo propio, así que Guardar pregunta dónde. El PDF sí queda en los recientes.
3. **`TeXSync.Pdfium`** es la única entrada a PDFium: tiene los binarios, las llamadas nativas y el cerrojo. Lo usan `Rendering` para dibujar figuras y `TeXSync.Formats.Pdf` para leer. Con PDFium en los dos módulos habría dos cerrojos, y PDFium no admite dos hilos a la vez.
4. **Cómo se deduce** (`TeXSync.Formats.Pdf`):

   | Del PDF | Al documento |
   | --- | --- |
   | Letras a la misma altura, con sus huecos | Renglones; las más pequeñas y movidas, índices y exponentes |
   | Pasillo en blanco con frases a los dos lados | Columnas, que se leen una tras otra |
   | Renglones a la misma distancia que llegan al borde | Un párrafo, también si sigue en otra columna o página; la palabra partida se une |
   | Letra mayor que la normal, o renglón corto en negrita | Título; su nivel sale de su número (2.1) o de su tamaño |
   | Viñeta, o números que siguen la cuenta | Lista, con el nivel de su sangría |
   | Rayas con texto en columnas, o renglones alineados | Tabla |
   | Fotos y dibujos | Figura: el JPEG tal cual o ese trozo de página como PDF, sin perder nitidez |
   | Fórmula en su propio renglón | Figura |
   | Texto o logotipo que se repite en el margen, número de página | Se quita |
   | Palabras más corrientes | Idioma del texto (español o inglés), para el corrector |
   | Página escaneada o sin texto legible | Una figura de la página entera |

5. **El tipo lo dice el programa que hizo el PDF** (Beamer, PowerPoint, Impress, Keynote, Google Slides), no la forma de la página ([ADR-0033](ADR-0033-articulos-y-presentaciones.md)). TeXSync firma las presentaciones que exporta para reconocerlas. De una diapositiva de Beamer por pasos se toma solo el último.
6. **El texto se dibuja sin ligaduras** (ti, fi), como Word si no se piden. Además, en el PDF exportado no se podían buscar, copiar ni volver a leer.

## Consecuencias

- El resultado se parece al original, pero no es idéntico: conviene revisarlo. La app lo avisa al abrirlo.
- El programa que hizo el PDF puede no estar escrito; entonces una presentación se abre como artículo, y «A presentación» la convierte.

## Límites

- Las fórmulas en su renglón se ven bien, pero no se editan como fórmulas; las que van dentro de un párrafo quedan como texto.
- No hay reconocimiento de texto (OCR) en páginas escaneadas.
- Las celdas combinadas quedan en su primera celda, y los colores de fondo no se leen.
- Las notas al pie quedan como párrafos al final de su página, y el índice, como tabla.
- Un PDF con contraseña no se abre.
