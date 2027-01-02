# ADR-0028: Figuras en PDF dibujadas con PDFium

- **Estado:** Vigente. Amplía la [ADR-0024](ADR-0024-ecuaciones-latex-y-ratex.md) y cambia la frontera de `TeXSync.Rendering`.
- **Fecha:** 2026-12-20

## Contexto

Las figuras de los artículos de LaTeX son casi siempre PDF. Se conservaban, pero solo se veía su nombre, y a Word no pasaban. Un motor propio de PDF (fuentes incrustadas, sombreados, transparencias, filtros) es un trabajo de meses.

## Decisión

1. **PDFium**, el motor de PDF de Chrome, dibuja la primera página. Se usan los binarios `bblanchon.PDFium.*` (Apache-2.0), sin JavaScript ni XFA, y solo lo llama el módulo `TeXSync.Pdfium` ([ADR-0034](ADR-0034-abrir-pdf.md)). No hay envoltorio .NET de terceros.
2. **Solo cuando hace falta.** Se referencia la biblioteca del sistema donde se compila y se carga al ver el primer PDF. Además, ninguna imagen se lee hasta que se dibuja su página.
3. **El tamaño lo lee `TeXSync.Formats.Latex`** (`PdfPageSize`), porque un formato no depende del renderizado: sigue el árbol de páginas hasta la primera y toma su caja y su giro.
4. **El modelo guarda el PDF original.** En LaTeX se copia tal cual. Para Word, `Pictures.WithPixels` lo acompaña de su copia en PNG (2000 píxeles de lado mayor). Si se pega en otro documento y este se guarda en LaTeX, se escribe el PDF.

## Consecuencias

- La app crece 7,9 MB en Windows x64 y unos 8 MB en los demás sistemas.
- PDFium lee archivos ajenos dentro del proceso: hay que mantener su versión al día.
- En un `.docx` guardado y vuelto a abrir se ve la copia en PNG; si la página pesa menos de 4 MB, su PDF viaja dentro de ella ([ADR-0049](ADR-0049-recorte-marco-y-paginas-de-pdf.md)).
- Un PDF cifrado o dañado se ve como un marco vacío o por su nombre. Con `page=N` se dibuja esa página, con su tamaño, y pasa a Word como PNG de esa página; si el PDF no la tiene, se ve el nombre.
- Los EPS no los dibuja PDFium: necesitan un intérprete de PostScript. Ghostscript es AGPL, así que se escribió uno propio ([ADR-0032](ADR-0032-eps-con-interprete-propio.md)).
- El mismo motor servirá para abrir y ver documentos PDF.
