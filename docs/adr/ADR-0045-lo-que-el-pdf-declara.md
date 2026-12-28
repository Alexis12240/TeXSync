# ADR-0045: Al abrir un PDF manda lo que él mismo declara

- **Estado:** Vigente. Amplía la [ADR-0034](ADR-0034-abrir-pdf.md).
- **Fecha:** 2026-12-28

## Contexto

TeXSync deducía los títulos, las listas y las tablas de un PDF por su forma. Eso falla cuando un título se ve como el texto, cuando algo en negrita no es un título o cuando una tabla no tiene rayas. Pero muchos PDF ya lo dicen: Word y LibreOffice etiquetan cada párrafo, título y celda, y LaTeX con `hyperref` guarda los títulos en los marcadores.

## Decisión

1. **`TeXSync.Pdfium` lee las etiquetas (`PdfTag`) y los marcadores**, y `Declared` decide si son de fiar. Solo entonces mandan sobre la forma. No lo son si casi todo es un título, si cada renglón es un párrafo o si toda la página es uno solo.
2. **Títulos.** Con etiquetas, son los que la llevan, con su nivel. Con marcadores, los que están en ellos y los que se ven igual. Muchos solo llevan los capítulos: un apartado con su número (2.1) sigue siendo un título, y su nivel sale de ese número.
3. **El título del documento va antes que el primero que dice el archivo.** Algo más grande que venga después no lo es.
4. **Tablas.** Las filas, las celdas, las que ocupan varias y el encabezado salen de las etiquetas (`DeclaredTables`). Las rayas, los fondos y los anchos siguen saliendo de la página, porque el archivo no los cuenta.
5. **Una tabla partida entre dos páginas es una sola.** Cada fila tiene un sitio en la tabla entera: si la última de una página y la primera de la siguiente son la misma, sus celdas se juntan. El encabezado repetido no lleva etiqueta: son los renglones sueltos que hay justo encima.
6. **Fórmulas.** Primero vale el MathML de Word, después el LaTeX que lleve la etiqueta como descripción y, si no hay ninguno, se leen sus letras con `FormulaReader`, sabiendo ya dónde empiezan y acaban. Un LaTeX con órdenes desconocidas no se usa.

## Consecuencias

- Un PDF sin etiquetas ni marcadores se abre igual que antes.
- Medido con 124 documentos pasados a PDF con LibreOffice, 110 de ellos inventados al azar y 14 con las plantillas y la tesis de prueba, comparando con el documento de partida. Los 60 más variados pasan del 49 % al 100 % de títulos con su nivel y del 48 % al 94 % de tablas idénticas; los 50 con tablas sin rayas, del 0 % al 100 % de tablas.

## Límites

- Si una fila sin nada escrito no lleva etiqueta, se pierde.
- Una columna vacía en todo un trozo de tabla no se sabe dónde empieza: se reparte el hueco.
- Sin etiquetas, una tabla que solo tiene una raya bajo su encabezado se lee sin él.
