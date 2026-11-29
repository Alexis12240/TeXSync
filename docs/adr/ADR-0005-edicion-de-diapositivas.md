# ADR-0005 — Proyección y edición de diapositivas

**Estado** · Implementado en Fase 2 para contenido de texto.

La vista PowerPoint de TeXSync usa la misma división por líneas en blanco que la salida `.pptx`. El adaptador define los rangos de diapositiva. `ReadSlides` devuelve sus textos y la revisión del documento. `EditSlide` reemplaza un rango mediante la IR tras comprobar la revisión, la posición de la diapositiva y sus separadores. Una edición de texto conserva la cantidad y el orden de las diapositivas. Cuando el delimitador es inválido, `ChangeEvent.diagnostic` devuelve el motivo y el documento conserva su revisión.

La vista WinUI mantiene el índice de selección por panel. Las miniaturas y el escenario 16:9 representan el texto de la misma proyección que se exporta. Las imágenes, diseños complejos y otros objetos nativos de Office todavía requieren adaptadores de mayor fidelidad.
