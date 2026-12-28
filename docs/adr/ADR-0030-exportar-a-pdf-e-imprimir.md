# ADR-0030: Exportar a PDF con Skia e imprimir a través del PDF

- **Estado:** Vigente. Amplía la frontera de `TeXSync.Rendering` con SkiaSharp.
- **Fecha:** 2026-12-20. Punto 3 cambiado el 2026-12-28.

## Contexto

Word guarda como PDF e imprime. TeXSync ya pagina y dibuja con Skia, a través de Avalonia. Avalonia no tiene impresión, y cada sistema imprime de una forma distinta (GDI y XPS en Windows, CUPS en Linux y macOS).

## Decisión

1. **El PDF lo escribe Skia** (`SKDocument.CreatePdf`), el mismo motor que dibuja la pantalla. `PdfExport.WriteAsync` pagina el documento y dibuja cada página con el mismo código (`Primitive.Draw`) sobre el lienzo PDF. El texto sale como texto, con las fuentes incrustadas y reducidas a los caracteres usados y una tabla `ToUnicode`, así que se puede buscar y copiar. Las líneas, los bordes y las fórmulas salen como vectores, y las imágenes con su resolución.
2. **Escala exacta:** una unidad de página (1/96 in) mide ¾ de punto. Skia escala el contenido por 72 / `RasterDpi`, así que `RasterDpi` vale 96.
3. **Imprimir es mandar ese PDF a la impresora elegida, sin otro programa.** En macOS y Linux, con `lp`. En Windows lo hace `WindowsPrinter`: pide a la impresora el papel y la orientación de cada página y PDFium la dibuja en su contexto de dispositivo (`FPDF_RenderPage`), con letras y líneas como trazos.
   - Cada página va a su tamaño real. Si la impresora no tiene ese papel, va centrada en el que ponga y solo se reduce si no cabe.
   - Las copias las hace la impresora si sabe ordenarlas; si no, el documento se repite en el mismo trabajo.
   - Una página con transparencias va como imagen a unos 300 puntos por pulgada: GDI no deja leer lo ya pintado en una impresora, y los colores mezclados saldrían mal.
   - Si algo falla, se dice la causa y se puede elegir otra impresora.

   Antes, en Windows se usaba el verbo `print` del programa de PDF predeterminado. Con Edge no llegaba nada a la impresora, y nadie se enteraba.
4. `TeXSync.Rendering` referencia `Avalonia.Skia`, que trae SkiaSharp. Ya iban dentro de la app, así que no crece.

## Consecuencias

- Lo que se imprime y lo que se exporta es lo que se ve, página por página.
- En «Microsoft Print to PDF» el texto sale como trazos y no se puede buscar. Para eso está Exportar PDF.
- El PDF aún no lleva marcadores de los títulos, enlaces ni etiquetas de accesibilidad (PDF/UA). Skia sabe escribir las tres cosas: quedan para cuando el modelo tenga enlaces.
