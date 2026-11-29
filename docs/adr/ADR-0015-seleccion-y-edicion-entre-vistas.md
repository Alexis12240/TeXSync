# ADR-0015 — Selección y edición entre vistas

## Estado

Aceptado para la fase 2.

## Decisión

LocateSource devuelve un intervalo UTF-16 en el LaTeX que proyecta el IR. Las selecciones del cuerpo usan desplazamientos UTF-8 del texto. Las celdas y las figuras se localizan por sus identificadores en la edición actual. La revisión impide localizar un elemento tras un cambio de documento.

La salida compilada añade posiciones SyncTeX del archivo raíz como campos opcionales del resultado. La vista identifica la línea asociada sin entregar archivos temporales a la interfaz. Las coordenadas se ajustan al tamaño de página de Windows. ReplaceSourceLine permite modificar líneas de prosa desde la vista compilada y escapa el texto antes de sustituir esa línea. Las construcciones LaTeX se editan en la fuente. InsertSourceBlock añade referencias y ecuaciones a la fuente completa mediante el mismo formateador que usa la proyección del IR. El compilador resuelve las referencias locales con una segunda pasada cuando corresponde.

AlignFigure cambia la alineación horizontal persistida en el IR. Los proyectos anteriores mantienen el centrado. La proyección LaTeX admite las tres posiciones y las reimporta. El anclaje vertical usa los límites del párrafo del documento.

La edición nativa de Word y PowerPoint usa el IR. Los documentos con construcciones que exceden ese modelo mantienen su maquetación compilada para lectura hasta que se amplíe la conversión.
