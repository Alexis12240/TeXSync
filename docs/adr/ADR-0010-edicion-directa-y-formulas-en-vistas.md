# ADR-0010 — Edición directa y fórmulas en vistas y exportaciones

## Estado

Aceptado para la fase 2.

La descripción siguiente corresponde al lote original. Las decisiones posteriores ampliaron las fórmulas, el soporte de contenido estructurado de Office y la edición de figuras en la hoja. [ADR-0011](ADR-0011-formulas-compuestas-y-edicion-en-vivo.md) · [ADR-0014](ADR-0014-contenido-de-office-y-tablas.md) · [ADR-0018](ADR-0018-edicion-de-hoja-y-reubicacion.md)

## Decisión

Las vistas paginadas de Word y PDF editan rangos de texto de la revisión dibujada mediante `HitTestPdf` y `ReplaceText`. La vista de PowerPoint usa la revisión de la diapositiva y `EditSlide`. Al salir del campo o confirmar, el núcleo aplica el cambio y WinUI vuelve a proyectar las vistas. Esc cancela la edición pendiente. El editor LaTeX envía el borrador al terminar una pausa de escritura y conserva el último documento válido si el núcleo rechaza la sintaxis.

La proyección LaTeX admite ecuaciones de display nuevas delimitadas por `\[` y `\]`, con las expresiones, fracciones y raíces compatibles con el IR. Las ecuaciones existentes mantienen sus identidades y pueden actualizarse en el bloque generado. La transacción incorpora los nuevos elementos y el texto en una misma revisión. No se modifican el esquema FlatBuffers ni los símbolos ABI.

El maquetador de PDF incorpora las ecuaciones ancladas. La exportación Word emite ecuaciones OMML para los tipos admitidos. La importación Word sigue siendo de texto y la exportación de figuras a Word permanece pendiente. En el editor Word, arrastrar una figura modifica su ancla en el flujo del documento, según el ADR-0009. La colocación libre en diapositivas requiere un modelo de posiciones de objetos.

## Consecuencias

La exportación de citas y bibliografía académica sigue disponible en el paquete LaTeX. Los comandos matemáticos ajenos a la gramática compatible dejan el borrador en el editor para que se pueda corregir.
