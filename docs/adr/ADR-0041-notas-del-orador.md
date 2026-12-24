# ADR-0041: Notas del orador

- **Estado:** Vigente.
- **Fecha:** 2026-12-24

## Contexto

PowerPoint guarda las notas de cada diapositiva en una página aparte y Beamer, en `\note{...}`. TeXSync conservaba las primeras sin mostrarlas y perdía las segundas al convertir.

## Decisión

1. **Las notas son texto del párrafo que empieza la diapositiva** (`Paragraph.Notes`): su ancla en PowerPoint y su título en Beamer. Es el mismo dato en los dos formatos, así que pasa de uno a otro sin convertirlo.
2. **No forman parte de la huella**: cambiarlas no reescribe la diapositiva.
3. **En PowerPoint** se cambia solo el cuadro de texto de `notesSlide`; los párrafos que siguen igual conservan su formato. Si la presentación no tenía notas, se añaden el patrón de notas y su tema, que PowerPoint exige.
4. **En Beamer** se leen todas las `\note` de una diapositiva, también las que van tras ella, y se escribe una antes de `\end{frame}`.
5. **En la app** se escriben bajo la diapositiva y se deshacen con el resto del documento.

## Consecuencias

- El formato propio de una nota (negritas, colores) se conserva en PowerPoint mientras no se cambie su párrafo, pero no se ve ni pasa a Beamer.
- En un `.tex`, las notas se cambian en el código, no en un cuadro.
- Una diapositiva duplicada se lleva sus notas, como en PowerPoint.
- Un artículo no tiene notas del orador: al convertir una presentación en artículo se quedan fuera.
