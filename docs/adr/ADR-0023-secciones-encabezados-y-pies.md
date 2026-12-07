# ADR-0023: Secciones, encabezados y pies

- **Estado:** Vigente. Amplía la [ADR-0020](ADR-0020-traductor-docx-hibrido.md).
- **Fecha:** 2026-12-07

## Contexto

El modelo tenía una sola página por documento (el `w:sectPr` final) y no mostraba encabezados ni pies. En Word, cada sección termina en un párrafo cuyo `w:pPr` lleva un `w:sectPr`. Ese salto viaja con la marca de párrafo al partir o unir párrafos. Los encabezados y pies son partes aparte (`header*.xml`, `footer*.xml`), con sus propias relaciones, y numeran las páginas con campos.

## Decisión

1. **La sección es del párrafo que la cierra.** `Paragraph.Section` (`Section(Page, Headers, Start)`) es la sección que termina en ese párrafo. La última sección sigue en `Document.Page`, `Document.Headers` y `Document.LastSectionStart`. Al partir un párrafo, el salto queda en la segunda mitad. Al unir dos, queda el del último. La huella del párrafo solo registra si tiene salto. El `w:sectPr` original se copia tal cual al párrafo que lo lleve ahora.
2. **Encabezados y pies de solo lectura.** Se leen como bloques con el mismo lector, un `DocxSource` propio por parte y las relaciones de esa parte (`PackageIndex.ForPart`). Cada parte se lee una vez aunque varias secciones la usen. Sus imágenes se suman a `Document.Resources`. El escritor no los toca: sus partes se copian intactas.
3. **Campos calculados al mostrar.** `Inline.Field` guarda la instrucción del campo cuyo resultado muestra el elemento, tanto en `w:fldSimple` como en los campos complejos (`w:fldChar` begin/separate/end con `w:instrText`). No entra en la huella. La maquetación sustituye `PAGE`, `NUMPAGES` y `SECTIONPAGES` en encabezados y pies.
4. **Maquetación por secciones.** Cada sección tiene su página. Los encabezados no definidos se heredan de la sección anterior. Se elige el de primera página (`w:titlePg`), el de página par (`w:evenAndOddHeaders`) o el normal. El cuerpo empieza bajo el encabezado si este no cabe en el margen, y lo mismo con el pie. Las secciones `evenPage` y `oddPage` añaden una página en blanco si hace falta. Encabezado y pie van en `LaidOutPage.Decorations`, atenuados y fuera de la detección de clics.

## Consecuencias

- 34 documentos del corpus muestran encabezados o pies. Los 118 documentos (con el nuevo `sections.docx`) siguen sin pérdidas y sin errores de esquema tras editar.
- Aún no se editan los encabezados y pies ni las propiedades de una sección intermedia. Tampoco se maquetan columnas ni la numeración con formato (`w:pgNumType`, `\* roman`).
