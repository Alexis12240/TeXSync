# ADR-0030: Exportar a PDF con Skia e imprimir a través del PDF

- **Estado:** Vigente. Amplía la frontera de `TeXSync.Rendering` con SkiaSharp.
- **Fecha:** 2026-12-20

## Contexto

Word guarda como PDF e imprime. TeXSync ya pagina y dibuja con Skia, a través de Avalonia. Avalonia no tiene impresión, y cada sistema imprime de una forma distinta (GDI y XPS en Windows, CUPS en Linux y macOS).

## Decisión

1. **El PDF lo escribe Skia** (`SKDocument.CreatePdf`), el mismo motor que dibuja la pantalla. `PdfExport.WriteAsync` pagina el documento y dibuja cada página con el mismo código (`Primitive.Draw`) sobre el lienzo PDF. El texto sale como texto, con las fuentes incrustadas y reducidas a los caracteres usados y una tabla `ToUnicode`, así que se puede buscar y copiar. Las líneas, los bordes y las fórmulas salen como vectores, y las imágenes con su resolución.
2. **Escala exacta:** una unidad de página (1/96 in) mide ¾ de punto. Skia escala el contenido por 72 / `RasterDpi`, así que `RasterDpi` vale 96.
3. **Imprimir es mandar ese PDF al sistema.** En Windows, con el verbo `print` del programa de PDF predeterminado; si no lo tiene, el PDF se abre para imprimirlo desde ese programa. En macOS y Linux se usa `lp`, que va a la impresora predeterminada. No hay controlador de impresión propio.
4. `TeXSync.Rendering` referencia `Avalonia.Skia`, que trae SkiaSharp. Ya iban dentro de la app, así que no crece.

## Consecuencias

- Lo que se imprime y lo que se exporta es lo que se ve, página por página.
- Por ahora no hay diálogo propio de impresión (impresora, copias, páginas). El rango de páginas ya existe en `PdfExport` para cuando lo haya.
- El PDF aún no lleva marcadores de los títulos, enlaces ni etiquetas de accesibilidad (PDF/UA). Skia sabe escribir las tres cosas: quedan para cuando el modelo tenga enlaces.
