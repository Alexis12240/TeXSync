# ADR-0027: Índice, referencias y notas en el modelo

- **Estado:** Vigente. Amplía la [ADR-0025](ADR-0025-formatos-office-y-latex.md).
- **Fecha:** 2026-12-20

## Contexto

Un `.tex` guarda `\ref{fig}`, no el número; Word guarda el campo `REF` y, además, el último número calculado. Sin una idea común, el índice, las referencias y las notas se veían como la orden o se perdían al pasar de un formato a otro.

## Decisión

1. **Notación neutra.** El modelo tiene `Bookmark` (un punto o un tramo con nombre), `Note` (nota al pie o al final), `Wrapper.Target` (destino de un vínculo) y `Equation.Numbers`. Lo que se calcula es texto con una instrucción en `Inline.Field` o `Block.Field`, con la sintaxis de los campos de Word (`REF`, `PAGEREF`, `SEQ`, `STYLEREF`, `TOC`, `BIBLIOGRAPHY`), que ya es pública y cubre lo de LaTeX.
2. **Un solo cálculo.** `ReferenceIndex` numera el documento en una pasada y `Fields.Update` pone al día los campos y las entradas del índice. Solo se usa cuando `Document.LiveFields` es verdadero: en los documentos leídos de LaTeX, que no guardan los números. En un `.docx` se respetan los guardados, como hace Word hasta que se pide actualizar.
3. **Páginas.** El editor maqueta, pone los números de página y, solo si alguno cambió, vuelve a maquetar; los bloques que no cambian salen de la caché.
4. **LaTeX no pierde nada.** El texto calculado ocupa un tramo vacío del archivo: al guardar, la orden original se copia tal cual.
5. **Hacia Word** se escriben campos, marcadores, notas y vínculos reales, y el índice en su control de contenido, así que Word puede actualizarlos. **Hacia LaTeX** salen `\ref`, `\eqref`, `\cite`, `\footnote`, `\href`, `\tableofcontents`, `\caption`, `thebibliography` y entornos de ecuación numerados. Si una referencia no se puede expresar, se escribe su texto.
6. **Títulos fuera del índice.** `\section*` es un título que no sale en el índice: `ParagraphStyle.UnlistedLevel`, y en Word un estilo «Título N sin índice», porque Word ignora el nivel de esquema directo en sus estilos de título. Al revés, si ningún título de Word lleva número se usa `secnumdepth` 0 y no `\section*`, para que sigan en el índice.
7. **Números de las notas.** Son de la sección (`PageSetup.Footnotes` y `Endnotes`) y siguen la cuenta de Word, comprobada con Word de escritorio: sin reinicio, el número es el orden de la nota en todo el documento más el inicio de su sección, aunque una sección anterior haya empezado de nuevo; al reiniciar por página se empieza en 1. LaTeX sigue siempre la cuenta anterior, así que se escribe `\setcounter{footnote}` donde las dos no coinciden.
8. **Índice alfabético.** `IndexEntry` es un punto del texto sin ancho (`XE`, `\index`) y el índice, un bloque con el campo `INDEX` que calcula `Fields.Update` como el de contenido. En LaTeX lo compone makeindex, con una clave sin acentos para que el orden sea el de Word.

## Consecuencias

- Reiniciar las notas en cada página en LaTeX pide compilar dos veces, y el índice alfabético, pasar makeindex.
- La bibliografía que viene de un `.bib` se edita en Referencias › Fuentes, y sus cambios se guardan en ese `.bib` (ADR-0031).
- `\input` e `\include` se abren como parte del documento y cada cambio se guarda en su archivo. Con «Guardar como» queda un solo archivo. No se abren dentro de tablas o fórmulas, ni si están repetidos o no cierran lo que abren.
- Las citas autor-año de natbib (`\citet`, `\citep`, `\citeauthor`...) se ven como en el PDF si cada `\bibitem` lleva su etiqueta `[Autor(Año)]`; si no, con números.
- Los campos `CITATION` de Word pasan a LaTeX como texto, y las notas al final, como notas al pie (se avisa).
- Los estilos de numeración propios de las leyendas se normalizan al «Figura 1: » de LaTeX.
