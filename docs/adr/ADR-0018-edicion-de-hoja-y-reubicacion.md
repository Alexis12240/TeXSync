# ADR-0018 — Edición de hoja y reubicación de figuras

La vista Word presenta controles de escritura en el flujo de la hoja. El texto, los saltos explícitos y los elementos académicos se proyectan desde el documento. La interfaz publica las ediciones como sustituciones por rango UTF-8 y revisión. La maquetación PDF sigue produciéndose en Rust.

El mensaje aditivo `ReanchorFigure` del contrato v1 reubica una figura por desplazamiento UTF-8 en la revisión indicada. El IR valida la posición y persiste el nuevo anclaje. La proyección LaTeX y los exportadores reciben el mismo anclaje.

Un documento nuevo existe en memoria hasta el primer guardado. Las instantáneas `.tsync` admiten texto y recursos incrustados. Las fuentes LaTeX externas siguen usando el formato de carpeta para resolver archivos asociados.

El exportador PowerPoint usa los anclajes del documento para asignar figuras y tablas a su diapositiva. Escribe imágenes y tablas OOXML editables. La maquetación y el tema de presentaciones importadas no forman parte de esta proyección.
