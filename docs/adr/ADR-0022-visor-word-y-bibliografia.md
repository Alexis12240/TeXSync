<!-- SPDX-License-Identifier: Apache-2.0 -->
# ADR-0022 — Visor Word y biblioteca de citas

**Estado:** Vigente.

El IR guarda la colocación de figuras, el recorte reversible, el pie, la forma y el grupo en el objeto académico original. El recorte conserva los bytes de la imagen. Las entradas bibliográficas se almacenan por clave en el documento CRDT y las referencias nativas se anclan al texto. Las instantáneas anteriores usan los valores predeterminados cuando falta una propiedad.

El adaptador LaTeX traduce el ajuste de texto, los grupos y el recorte a la sintaxis correspondiente. Las modificaciones sobre código existente emplean rangos de comandos y preservan los comentarios y los entornos literales. La biblioteca nativa puede conservar referencias sin insertar una copia por cada uso.

El esquema compartido amplía el ABI TSV1 con mensajes al final de la unión. La API de escritorio dirige los movimientos de figura a UpdateFigurePlacement. Los discriminantes anteriores siguen disponibles para clientes ABI v1. La forma se almacena como una propiedad semántica que acompaña su representación raster para conservar la compatibilidad con los exportadores existentes.

El visor Word usa WinUI y Win2D. Los servicios de metadatos DOI y del corrector de Windows viven fuera de la UI. El DOI se consulta al solicitar la importación y el resultado se revisa en el formulario antes de guardarlo.

El formato de caracteres usa marcas nativas de Automerge con posiciones UTF-8. Las notas, los índices, los marcadores y los datos de gráficos se guardan con anclas CRDT. Las combinaciones horizontales referencian el identificador estable de la tabla y conservan el contenido de las celdas para poder dividirlas. El seguimiento guarda una versión de referencia del texto para comparar y aceptar o rechazar sus cambios.

La biblioteca LaTeX sigue el grafo de archivos del proyecto. Un cambio de clave actualiza el borrador activo y aplica sustituciones sobre los archivos incluidos y las entradas BibTeX. El adaptador valida las rutas y los contenidos antes de escribir y repone los archivos ya modificados cuando falla una escritura y su contenido sigue siendo el esperado. TSV1 agrega los campos opcionales de proyecto al final de los mensajes existentes y las operaciones de autoría al final de la unión.


Las preferencias de ancho y estilo de tablas se guardan por identificador de objeto académico. La posición de capa y el estilo de marco pertenecen al metadato visual de las figuras. Se agregan campos opcionales y se anexa la mutación de formato de tablas a la unión TSV1, conservando el orden de los mensajes anteriores. Los documentos previos usan los valores predeterminados cuando las propiedades no existen.
