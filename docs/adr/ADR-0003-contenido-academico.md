# ADR-0003 — Figuras, ecuaciones y citas ancladas

**Estado** · Implementado en el primer lote de contenido académico de Fase 2.

## Representación y edición

La IR conserva el cuerpo de texto y una lista de elementos académicos en el mismo documento Automerge. Cada entrada tiene un cursor persistente dentro del cuerpo, que sigue a su posición durante las ediciones. Si se elimina el texto al que apunta, se aplica la posición resuelta por Automerge. El orden de la lista desambigua varios elementos insertados en la misma posición. El estado canónico incluye los bytes de las figuras y los campos de matemáticas y bibliografía. Las proyecciones de WinUI no participan en la convergencia.

El editor admite añadir y quitar figuras PNG o JPEG con pie, expresiones matemáticas, fracciones, raíces cuadradas y citas con autor, título y año. Las expresiones admiten símbolos y dígitos de superíndice y subíndice en Unicode. La IR conserva esta notación semántica. El adaptador de salida convierte los símbolos a LaTeX.

## Contrato binario

El identificador `TSV1`, los discriminantes existentes y los seis símbolos de ADR-0001 se conservan. `ts_doc_dispatch` añade `InsertAcademic`, `RemoveAcademic`, `ReadAcademic` y `ReadLatex`. El puente traduce el índice de WinUI a un desplazamiento UTF-8 en el cuerpo normalizado. El resultado de `ReadAcademic` contiene campos de texto y bytes de imagen. `ReadLatex` entrega el código generado como proyección de solo lectura. El código de resultado `InvalidAcademicContent = 8` señala datos inválidos o contenido fuera de los límites de la IR. `AcademicExportRequiresLatex = 9` protege los elementos del documento cuando el adaptador solicitado solo admite texto.

## Exportación

`DocumentFormat.LatexProject = 4` genera un ZIP con `documento.tex` y sus figuras usando rutas relativas. El adaptador escapa el texto y crea la bibliografía con `thebibliography`. El ZIP se puede extraer y compilar dos veces con pdfLaTeX para resolver las referencias. La vista PDF actual muestra el texto. La maquetación nativa de los elementos, la importación de LaTeX y la preservación de estos elementos en Word y PowerPoint siguen pendientes.
