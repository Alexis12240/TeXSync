# ADR-0044: Un `.tex` se ve en las páginas y en Word como en su PDF

- **Estado:** Vigente.
- **Fecha:** 2026-12-28

## Contexto

Al abrir un `.tex`, las páginas y el documento de Word conservaban el texto, pero no el aspecto: otra letra, tablas sin colores ni anchos, espacios de Word y, según cómo se escribiera, ni siquiera el encabezado.

## Decisión

1. **Se interpreta el LaTeX, no su PDF.** Convertir el PDF daría un parecido mayor, pero cortaría el vínculo con el código: ya no se podría editar en una vista y guardar en la otra.
2. **El lector pone las medidas de LaTeX en el modelo** (letra, distancia entre líneas, `\topsep`, `\parskip`, leyendas, títulos, tablas). Son formato de los nodos leídos, así que no llegan al archivo si no se cambian.
3. **Los espacios se suman como en TeX** (`Skips`): `\vspace` se suma y `\addvspace` solo pone lo que falta. El modelo, como Word, deja entre dos párrafos el mayor de los dos; el lector traduce uno en otro.
4. **Se siguen las órdenes de página que un documento guarda en sus propias macros sin argumentos**, porque es habitual poner ahí todo el encabezado.
5. **Un encabezado con varios renglones es una tabla sin bordes**, que Word y TeXSync muestran igual.
6. **Latin Modern va dentro de TeXSync y del `.docx`.** Su espacio duro se deja con el ancho del normal, como en LaTeX, y se le añaden los espacios de ancho fijo que no trae (el fino de `\,` y otros): sin ellos, Word cambia de letra a media línea.
7. **Los documentos de LaTeX dividen palabras con guiones**, salvo que pidan lo contrario.

## Consecuencias

- LaTeX elige los cortes de un párrafo entero y Word los de cada renglón: algunas líneas acaban en otra palabra.
- No se imitan todavía el título a todo el ancho de un artículo a dos columnas, el espacio elástico en mitad de una portada ni las cajas con marco (`\fcolorbox`).
- En Word las fórmulas usan la letra de fórmulas de Word.
