# ADR-0007 · Archivos LaTeX y anclas del esquema

**Estado** · Aceptado. La decisión sobre la superficie de código se sustituyó por el editor nativo del ADR-0008. Los campos de anclaje y las rutas LaTeX siguen vigentes. [ADR-0008](ADR-0008-editor-nativo-y-revision-latex.md)

`AcademicEntry` incorpora dos campos al final de la tabla FlatBuffers v1. `latex_path` contiene la ruta relativa de una figura tal como aparece en el código LaTeX y en el ZIP. Los demás bloques dejan el campo ausente. `position` conserva el índice de bytes UTF-8 del ancla en el texto del documento. Los lectores anteriores pueden ignorar estos campos sin cambiar el ABI ni el formato del proyecto.

`texsync-io` conserva la autoridad sobre los nombres del ZIP. El explorador presenta el archivo principal `documento.tex` y las figuras exportables. Los nombres de imagen del ZIP se generan desde el índice de bloque y el formato de imagen validado por el IR.

La decisión original usaba Monaco empaquetado localmente y un puente para intercambiar texto, posición del cursor y acciones con WinUI. El editor nativo vigente conserva `TeXSync.Interop` y el contrato FFI para el guardado, la validación y la actualización del documento.
