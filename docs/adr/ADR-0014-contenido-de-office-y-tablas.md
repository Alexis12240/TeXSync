# ADR-0014 — Contenido estructurado de Office y tablas

## Estado

Aceptado para la fase 2.

## Decisión

Los adaptadores de Word y PowerPoint construyen el documento de Rust con texto y elementos anclados. El reemplazo del documento y la invalidación de la maquetación ocurren tras validar la importación completa. Las imágenes PNG y JPEG se resuelven mediante relaciones internas del paquete.

La tabla del IR guarda filas y celdas de texto. La proyección LaTeX usa un entorno tabular y permite editar sus celdas. El diseño de las páginas nativas envuelve el contenido por columna y comparte la geometría de celdas con el visor y el PDF exportado. El exportador DOCX escribe tablas de Word, imágenes del paquete y las fórmulas compatibles. Las posiciones absolutas, las celdas combinadas y los estilos de Office necesitan representación adicional.

El esquema FFI añade el tipo Table y campos opcionales al final de AcademicEntry para sus filas y los datos de referencia. PdfPage añade la geometría de celdas. EditTableCell edita una celda con revisión del documento. InsertAcademic añade campos opcionales para publicación e identificador. El snapshot conserva las tablas como valores de la lista de contenido anclado y trata los campos de referencias ausentes en proyectos antiguos como vacíos.
