# ADR-0051: Un PDF se selecciona y se copia por el orden en que se lee

- **Estado:** Vigente. Amplía la [ADR-0037](ADR-0037-pdf-tal-cual.md).
- **Fecha:** 2026-12-29

## Contexto

Al ver un PDF tal cual, la selección seguía el orden en que el archivo escribe las letras: un rectángulo por racha, encimados en las fórmulas, y el texto copiado con los renglones y los guiones de la página. En los PDF de LaTeX con las fuentes de siempre, además, «función» se copiaba «funci´on».

## Decisión

1. **`PdfReading` (`TeXSync.Rendering`) ordena las letras de una página por su sitio**: columnas, renglones, pisos de las fórmulas, celdas y párrafos. No convierte el PDF ni usa el modelo; deducir un documento sigue siendo de `Formats.Pdf`, que además mira trazos, imágenes y etiquetas y es demasiado lento para hacerlo al mover el ratón.
2. **`PdfLetter` dice también su línea base, su tamaño y lo que pinta un signo grande.** El rectángulo que da la fuente no basta: algunas reservan varias veces su alto, y los paréntesis de TeX cuelgan de su línea base.
3. **El ratón busca primero la columna, después el renglón y al final la letra.** El blanco junto a un renglón corto es de ese renglón, y el número de la página solo cuenta encima de él.
4. **La selección se pinta como una sola figura.** Resaltar y anotar guardan un rectángulo por renglón, sin que se pisen; una fórmula entera es uno.
5. **Se copian párrafos**, con las celdas separadas por tabuladores. Un guion al final de un renglón se quita, salvo que el propio texto o los diccionarios digan que es de la palabra. `Rendering` no conoce los diccionarios: la app le pasa la pregunta.
6. **Buscar sigue el orden del archivo**, como hasta ahora.

La idea de la figura única y de buscar el renglón antes que la letra viene de [textglide](https://github.com/exezbcz/textglide) (MIT), hecha para PDF.js. No se usa código suyo.

## Consecuencias

- Las fórmulas se copian como signos sueltos, no como LaTeX.
- Una tabla con varias líneas por celda se puede leer de lado a lado, y un párrafo partido por una figura se copia en dos trozos.
- «Traer a mi documento» deja de adivinar los párrafos por su cuenta.

## Comprobado

En Linux, con 17 artículos reales de arXiv (448 páginas, nueve de ellos a dos columnas): unos 20 ms por página y 0.16 s la que más, sin perder ninguna letra. De ahí salieron dos reglas más: una bibliografía numerada que sigue en la otra columna son columnas, y los rótulos de una figura no cuentan para decidirlo.

Falta verlo en Windows, con la pantalla al 125 y al 150 %, y pegar en Word.
