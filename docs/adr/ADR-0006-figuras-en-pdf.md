# ADR-0006 — Figuras en la maquetación PDF

**Estado** · Implementado en Fase 2 para figuras PNG y JPEG.

La reserva sobre las ecuaciones corresponde al lote original. Los ADR posteriores ampliaron la maquetación PDF a ecuaciones ancladas y fórmulas compuestas. [ADR-0010](ADR-0010-edicion-directa-y-formulas-en-vistas.md) · [ADR-0011](ADR-0011-formulas-compuestas-y-edicion-en-vivo.md)

La maquetación recibe las figuras ancladas al cuerpo, su proporción y su pie. Reserva espacio en la página antes de dibujar el pie. Una figura y su pie pasan juntos a la página siguiente si el espacio disponible es insuficiente. Las líneas del cuerpo conservan rangos UTF-8 editables. El pie se edita desde la vista visual.

`PdfPage.figures` añade un vector opcional a TSV1 con índices de los elementos académicos y rectángulos en puntos PDF. WinUI coloca las imágenes en esos rectángulos. La exportación usa los mismos rectángulos e incrusta los bytes con Krilla. La exportación PDF de documentos con citas o ecuaciones se mantiene reservada hasta que pueda conservarse ese contenido. El ZIP de LaTeX sigue disponible para documentos con todos los tipos de elemento.

El selector de plantillas puede crear un proyecto a partir de una instantánea TeXSync o importar el cuerpo de Word desde un archivo DOCX o DOTX. La importación DOTX usa el mismo recorrido OOXML que DOCX con el tipo de contenido de plantilla. La nueva sesión queda sin archivo asociado al origen.
