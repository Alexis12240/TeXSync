# ADR-0033: Artículos y presentaciones

- **Estado:** Vigente. Concreta la [ADR-0025](ADR-0025-formatos-office-y-latex.md) para PowerPoint y Beamer.
- **Fecha:** 2026-12-22

## Contexto

TeXSync abre documentos de texto (Word, LaTeX) y va a abrir presentaciones (Beamer, PowerPoint). La app necesita saber qué tiene delante para guardarlo con la clase o el formato que le toca y ofrecer lo que corresponde. La página no sirve para saberlo: hay artículos apaisados y presentaciones en vertical.

## Decisión

1. **El tipo es un dato del documento** (`Document.Kind`): `Article` o `Presentation`. Lo fija quien lo abre o lo crea:

   | Origen | Tipo |
   | --- | --- |
   | `.docx` y cualquier `.tex` que no sea `beamer` (`article`, `report`, `book`, KOMA, revistas...) | Artículo |
   | `.tex` con `\documentclass{beamer}` y `.pptx` | Presentación |

2. **La página no cambia el tipo, ni el tipo la página.** Tamaño, orientación y márgenes se editan igual en los dos y al guardar siguen siendo lo que eran. En Beamer se escriben con `\geometry` y `\setbeamersize`, porque la clase ya carga `geometry` y cargarlo con otras opciones no compila.
3. **Una presentación de PowerPoint tiene sus objetos en posición fija; una de Beamer es texto seguido.** Las dos son presentaciones. La diferencia no es de tipo, sino de cómo guarda cada formato sus diapositivas ([ADR-0025](ADR-0025-formatos-office-y-latex.md)). «Presentación» en la pestaña Archivo crea una de PowerPoint.
