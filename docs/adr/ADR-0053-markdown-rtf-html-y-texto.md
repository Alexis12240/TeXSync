# ADR-0053: Markdown, RTF, HTML y texto

- **Estado:** Vigente. Amplía la [ADR-0052](ADR-0052-motor-de-conversion.md) y la [ADR-0026](ADR-0026-portapapeles-con-formato.md).
- **Fecha:** 2027-01-02

## Contexto

Apuntes, respuestas de asistentes y documentación llegan en Markdown, a menudo con fórmulas; los programas viejos dan RTF, y la web, HTML. TeXSync ya sabía leer y escribir HTML y RTF, pero solo en el portapapeles.

## Decisión

1. **Se abren como un documento nuevo de Word, sin nombre**, igual que una plantilla: el archivo no cambia. En ellos no cabe todo lo que se edita, así que Guardar como los rechaza y remite a Exportar.
2. **Se exportan** desde «Otro formato», y se avisa de lo que no pasó. El motor vuelve a leer lo escrito para contarlo. De RTF solo se avisa de imágenes y comentarios: notas, fórmulas y vínculos no se cuentan, porque el lector propio no los recupera.
3. **`TeXSync.Formats.Markdown` es un analizador propio**, del Markdown de GitHub más fórmulas (`$`, `$$`, `\(`, `\[`). HTML y RTF usan los lectores y escritores del portapapeles.
4. **Las imágenes de un archivo solo salen de su carpeta o de las de dentro.** Nunca de la red ni de otra parte del equipo: un archivo ajeno no debe meter en el documento algo que no se eligió, ni avisar a nadie de que se abrió.
5. **Las imágenes de un `.md` exportado van al lado**, en `nombre_imagenes/`; las de una página web, dentro de ella.

## Límites

- Markdown no une celdas ni admite una tabla dentro de otra: queda su texto.
- Un título numerado pierde su número en Markdown y en HTML.
- En HTML, una ecuación va como código LaTeX, y las notas, al final de la página.
- De una página web no se leen las hojas de estilo, solo el formato de las etiquetas.
