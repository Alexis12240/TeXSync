# ADR-0007 · Archivos LaTeX y anclas del esquema

**Estado** · Aceptado

`AcademicEntry` incorpora dos campos al final de la tabla FlatBuffers v1. `latex_path` contiene la ruta relativa de una figura tal como aparece en el código LaTeX y en el ZIP. Los demás bloques dejan el campo ausente. `position` conserva el índice de bytes UTF-8 del ancla en el texto del documento. Los lectores anteriores pueden ignorar estos campos sin cambiar el ABI ni el formato del proyecto.

`texsync-io` conserva la autoridad sobre los nombres del ZIP. El explorador presenta el archivo principal `documento.tex` y las figuras exportables. Los nombres de imagen del ZIP se generan desde el índice de bloque y el formato de imagen validado por el IR.

La UI edita la proyección LaTeX mediante Monaco empaquetado localmente. El puente de la vista intercambia texto, posición del cursor y acciones con WinUI. El guardado, la validación y la sincronización con el documento siguen pasando por `TeXSync.Interop` y el contrato FFI existente. Para regenerar los recursos de Monaco, ejecutar `npm ci` y `npm run build` en `desktop/TeXSync.App/EditorSource`.
