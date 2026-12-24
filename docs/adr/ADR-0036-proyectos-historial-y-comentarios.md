# ADR-0036: Proyectos .tsync, historial y comentarios

- **Estado:** Vigente. Sustituye el formato `.tsync` de la [ADR-0004](ADR-0004-proyectos-y-edicion-latex.md).
- **Fecha:** 2026-12-24

## Contexto

Un documento de LaTeX son varios archivos, y ni LaTeX ni PowerPoint guardan versiones ni los comentarios de TeXSync. Además, el autoguardado escribe sobre el archivo de otro programa, y lo que TeXSync no sepa escribir se perdería.

## Decisión

1. **`.tsync` es un ZIP** con `proyecto.json` (índice), `documento/` (el documento en su propio formato, con sus imágenes y su bibliografía) y `partes/` (los archivos de las versiones, comprimidos y con su SHA-256 por nombre, para no repetir los iguales). El documento se puede sacar con cualquier programa que abra ZIP.
2. **`ProjectFile` es lo único que lee y escribe archivos con historial.** Mientras un proyecto está abierto, su contenido vive en una carpeta de `%LOCALAPPDATA%\TeXSync\Historial\Abiertos`.
3. **Los demás archivos conservan su formato.** Su historial y sus comentarios se guardan aparte, en `%LOCALAPPDATA%\TeXSync\Historial`. Los comentarios de Word siguen dentro del `.docx`.
4. **Antes de escribir por primera vez sobre un archivo que ya existía, se guarda entero** como la versión «Como estaba al abrir». Si no se puede guardar, el autoguardado no escribe.
5. Los guardados seguidos de una persona en 10 minutos son una sola versión. Se conservan 100; la primera y las que tienen nombre no se borran.
6. **Las diferencias se calculan en el modelo** (`Comparison`): como control de cambios en las páginas y por líneas en el código.
7. **Los archivos del proyecto se gestionan en la ventana** (`FilesPanel`). Borrar uno de un proyecto guarda antes una versión que lo contiene.

## Consecuencias

- Un documento nuevo se guarda como `.tsync`; exportar da el `.docx`, `.pptx`, `.tex` o `.pdf`.
- Mover un archivo que no es `.tsync` a otro equipo no lleva su historial.
