# ADR-0046: Las plantillas son archivos de su formato

- **Estado:** Vigente.
- **Fecha:** 2026-12-28

## Contexto

Las siete plantillas de «Proyecto nuevo» se armaban con código, y solo daban títulos y texto. Hacían falta plantillas variadas y con diseño para Word, PowerPoint y LaTeX, que pasen de un formato a otro, y poder usar como plantilla el documento de otra persona.

## Decisión

1. **Una plantilla es un `.docx`, un `.pptx` o un `.tex`** guardado en `src/TeXSync.App/Plantillas`. Se abre con el mismo lector que cualquier archivo: todo lo que TeXSync conserva de un documento sirve para una plantilla.
2. **Marcas `[Título]`, `[Autor]` y `[Fecha]`** se cambian en el archivo antes de leerlo, con los caracteres propios de cada formato protegidos. Valen también en las propiedades del archivo.
3. **Las propias se guardan enteras**, con sus imágenes, en `Plantillas/<nombre>` de la carpeta de ajustes. Si no llevan marcas, se copian tal cual.
4. **Las propiedades del archivo (`DocumentInfo`) son del modelo** y pasan entre Word, PowerPoint, LaTeX (`\hypersetup`) y PDF.
5. **Las miniaturas son la primera página** que dibuja la app, no una imagen aparte: no se quedan viejas.
6. **Las de Word y PowerPoint se generan** con `tools/plantillas`, y las de LaTeX se escriben a mano.

## Consecuencias

- Agregar una plantilla es agregar un archivo y un renglón en `Templates.All`; las pruebas la revisan sola.
- De PowerPoint a LaTeX pasan el texto, las tablas, las gráficas y las notas, pero no el diseño: ni fondos ni recuadros. El texto blanco de un recuadro toma el color de este para que se lea.
- Una marca escrita en trozos de formato distinto dentro de una plantilla propia no se reconoce.
