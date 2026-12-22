# ADR-0023: Secciones, encabezados y pies

- **Estado:** Vigente. Amplía la [ADR-0020](ADR-0020-traductor-docx-hibrido.md).
- **Fecha:** 2026-12-07

## Contexto

El modelo tenía una sola página por documento (el `w:sectPr` final) y no mostraba encabezados ni pies. En Word, cada sección termina en un párrafo cuyo `w:pPr` lleva un `w:sectPr`. Ese salto viaja con la marca de párrafo al partir o unir párrafos. Los encabezados y pies son partes aparte (`header*.xml`, `footer*.xml`), con sus propias relaciones, y numeran las páginas con campos.

## Decisión

1. **La sección es del párrafo que la cierra.** `Paragraph.Section` (`Section(Page, Headers, Start)`) es la sección que termina en ese párrafo. La última sección sigue en `Document.Page`, `Document.Headers` y `Document.LastSectionStart`. Al partir un párrafo, el salto queda en la segunda mitad. Al unir dos, queda el del último. La huella del párrafo solo registra si tiene salto. El `w:sectPr` original se copia tal cual al párrafo que lo lleve ahora.
2. **Encabezados y pies, cada uno con su parte.** Se leen como bloques con el mismo lector, un `DocxSource` propio por parte (en `HeaderFooter.Source`) y las relaciones de esa parte (`PackageIndex.ForPart`). Cada parte se lee una vez aunque varias secciones la usen, y el modelo comparte el mismo objeto. Sus imágenes se suman a `Document.Resources`. *(Ampliado el 2026-12-08: antes eran de solo lectura.)* Se editan como un documento cuyo cuerpo es el encabezado (`Editing.StoryDocument`) y `WithStory` los devuelve a todas las secciones que los usan. El escritor reescribe la parte de uno editado con su instantánea (lo que no cambió, byte a byte). Uno nuevo crea su parte y su relación, y la sección añade su referencia. La huella de la sección registra qué posiciones tienen encabezado y si son nuevos, para reescribir sus referencias y `w:titlePg`.
3. **Campos calculados al mostrar.** `Inline.Field` guarda la instrucción del campo cuyo resultado muestra el elemento, tanto en `w:fldSimple` como en los campos complejos (`w:fldChar` begin/separate/end con `w:instrText`). No entra en la huella. La maquetación sustituye `PAGE`, `NUMPAGES` y `SECTIONPAGES` en encabezados y pies.
4. **Maquetación por secciones.** Cada sección tiene su página. Los encabezados no definidos se heredan de la sección anterior. Se elige el de primera página (`w:titlePg`), el de página par (`w:evenAndOddHeaders`) o el normal. El cuerpo empieza bajo el encabezado si este no cabe en el margen, y lo mismo con el pie. Las secciones `evenPage` y `oddPage` añaden una página en blanco si hace falta. Encabezado y pie van en `LaidOutPage.Decorations`, atenuados y fuera de la detección de clics.
5. **Numeración por sección** *(2026-12-22)*. `PageSetup.Numbering` lleva el formato, el comienzo y el número de capítulo (`w:pgNumType`). `LaidOutPage.Number` es el número que se ve; `PAGE`, `PAGEREF`, los índices y `SECTIONPAGES` lo usan. Un encabezado sin definir está vinculado al anterior; uno vacío está quitado.
6. **Secciones en LaTeX** *(2026-12-22)*. Al exportar se escribe solo lo que cambia entre dos secciones (`\newgeometry`, estilo de `fancyhdr`, `\pagenumbering`, `multicols`). La página horizontal cambia el papel, no gira el texto como `pdflscape`: así el encabezado queda arriba, como en Word. Al abrir un `.tex`, las órdenes de página se anotan y el siguiente bloque abre una sección si algo difiere. Al guardar, si las secciones no cambiaron se copian; si cambiaron, se quitan todas las órdenes de página del cuerpo y se escriben las nuevas con el mismo escritor que al exportar. Los estilos de página que no cambiaron conservan su nombre.
7. **Dibujos en LaTeX** *(2026-12-22)*. `Formats.Latex` no sabe dibujar ni depende de `Rendering`: quien exporta le pasa un `LatexPainter` con dos funciones, convertir una imagen a PNG y dibujar un gráfico. Lo que va delante o detrás del texto se escribe con `\DelanteDelTexto` y `\DetrasDelTexto`, dos órdenes que el propio `.tex` define sobre los ganchos `shipout` de LaTeX y TikZ, sin paquetes nuevos. La página de cada objeto se anota en el `.aux`, así que hay que compilar dos veces.

## Consecuencias

- 34 documentos del corpus muestran encabezados o pies. Los 118 documentos (con el nuevo `sections.docx`) siguen sin pérdidas y sin errores de esquema tras editar.
- Los encabezados y pies se editan en la página, como en Word: doble clic sobre o bajo el texto entra en ellos y atenúa el cuerpo. Se quitan y se desvinculan de la sección anterior.
- `\chapter` pone en LaTeX el estilo `plain` en su primera página; al abrir un `.tex` no se reproduce, porque pediría una sección por capítulo.
