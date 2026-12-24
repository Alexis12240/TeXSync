# ADR-0035: El código LaTeX y las vistas

- **Estado:** Vigente. Amplía la [ADR-0033](ADR-0033-articulos-y-presentaciones.md).
- **Fecha:** 2026-12-24

## Contexto

LaTeX se escribe en su código, pero TeXSync solo dejaba editar las páginas. El diseño aprobado pide el código a un lado y las páginas al otro, y poder escribir en los dos.

## Decisión

1. **El documento sigue siendo uno solo, el del modelo.** El código no es otra copia: `LatexCode.Of` lo escribe a partir del documento y `LatexCode.Apply` lo lee y devuelve el documento nuevo. Guardar escribe ese mismo código, letra por letra.
2. **Lo escrito en el código llega a las páginas como una edición más**, así que se deshace como cualquier otra. Las imágenes y la bibliografía que aún no están en el disco no se pierden al volver a leerlo.
3. **El editor es [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit)** (MIT): dibuja solo las líneas que se ven, con números, selección y deshacer. Escribir uno propio no aportaría nada. `CodeEditor` lo envuelve y no sabe nada del documento.
4. **Las vistas se eligen en un sitio**, `ViewSwitch`: Editar, Dividida o Vista previa. En LaTeX se escribe en el código; en Word y PowerPoint, en las páginas, y su código LaTeX es de solo lectura.

## Consecuencias

- Mientras se escribe, las páginas esperan 300 ms sin teclas para leer el código entero.
- Si el documento tiene cambios sin guardar en archivos incluidos con `\input`, el código principal no se vuelve a leer hasta guardarlos.
