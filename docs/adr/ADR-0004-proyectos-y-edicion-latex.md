# ADR-0004 — Proyectos TeXSync y edición de código LaTeX

**Estado** · Implementado en Fase 2.

## Archivo de proyecto

`.tsync` guarda la instantánea Automerge que contiene el cuerpo, los elementos académicos y sus anclajes. La cabecera contiene los bytes `TSYNC\r\n\x01` y la longitud del título como entero de 32 bits little-endian. Después siguen el título UTF-8 de la sesión y los bytes de la instantánea. El título pertenece a los metadatos del archivo. Las figuras se conservan como parte de la instantánea y pueden reexportarse después de eliminar los archivos de origen.

El adaptador Rust limita el archivo a 64 MiB y el título a 1024 bytes. Un guardado escribe un temporal en el mismo directorio y reemplaza el destino tras completar la escritura. Al abrir se verifica la instantánea, se reconstruyen las proyecciones y se incrementa la revisión de la sesión. Un archivo inválido deja vigente el documento anterior.

## Proyección LaTeX editable

La vista trabaja sobre el código generado por el adaptador. WinUI conserva un borrador hasta pulsar Aplicar. Rust valida la revisión y proyecta de vuelta el cuerpo y las ecuaciones existentes en una sola actualización de Automerge. Conserva los objetos académicos y actualiza sus anclajes cuando cambia la posición del código.

El primer alcance admite texto con los escapes del generador y cambios en el contenido de expresiones, fracciones y raíces cuadradas existentes. El preámbulo, los delimitadores de bloques, las figuras y la bibliografía se conservan durante la edición de código. Los elementos se añaden y quitan desde el editor visual. Un borrador con comandos incompatibles se conserva en pantalla y el documento permanece en su revisión previa. El editor analiza el texto sin ejecutar un motor TeX.

## Extensión a TSV1

`ApplyLatex` recibe el código y la revisión de `ReadLatex`. `ChangeEvent` añade `diagnostic` para errores de proyección y `project_title` para `OpenProject`. `SaveProject` toma una ruta absoluta y el título. Los símbolos ABI y los discriminantes previos se mantienen. El formato ZIP de exportación LaTeX sigue disponible para intercambiar fuentes y figuras.
