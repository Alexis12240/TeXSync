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
   | `.pdf` | El que diga el programa que lo hizo ([ADR-0034](ADR-0034-abrir-pdf.md)) |

2. **La página no cambia el tipo, ni el tipo la página.** Tamaño, orientación y márgenes se editan igual en los dos y al guardar siguen siendo lo que eran. En Beamer se escriben con `\geometry` y `\setbeamersize`, porque la clase ya carga `geometry` y cargarlo con otras opciones no compila.
3. **Una presentación de PowerPoint tiene sus objetos en posición fija; una de Beamer es texto seguido.** Las dos son presentaciones. La diferencia no es de tipo, sino de cómo guarda cada formato sus diapositivas ([ADR-0025](ADR-0025-formatos-office-y-latex.md)). «Presentación» en la pestaña Archivo crea una de PowerPoint.
4. **El formato de destino decide el tipo cuando solo admite uno.** Guardar en `.docx` da siempre un artículo y guardar en `.pptx`, una presentación. Guardar en `.tex` conserva el tipo: `beamer` o `article`. «A presentación» y «A artículo», en la pestaña Archivo, hacen lo mismo sin elegir archivo. Como en cualquier cambio de formato, el resultado se abre aparte y el original no cambia.
5. **Todas las conversiones pasan por el modelo** (`Slides.AsFlow`, `AsSlides` y `AsArticle`); ningún formato conoce a otro. Una presentación en texto seguido empieza cada diapositiva con un párrafo de estilo `SlideTitle`, vacío si no tiene título.

   | De | A | Resultado |
   | --- | --- | --- |
   | Beamer | PowerPoint | Una diapositiva por cada una. Si el contenido no cabe, se reduce con la escala de texto de la forma, como hace PowerPoint |
   | PowerPoint | Beamer | Un `frame` por diapositiva: el título y luego lo demás de arriba abajo. La de título pasa a `\titlepage` |
   | Artículo | Presentación | Una diapositiva de título y otra por sección o subsección. Lo que no cabe con letra legible sigue en otra con el mismo título; las tablas largas repiten su cabecera |
   | Presentación | Artículo | Texto seguido en la página de la región. Los títulos de diapositiva son secciones, y los iguales seguidos, una sola |

6. **Una plantilla se abre como documento nuevo.** `.dotx`, `.dotm`, `.potx` y `.potm` se abren sin nombre ni archivo, y no se guarda en ellos. Al guardar en `.docx` o `.pptx`, la parte principal pasa a ser la de un documento normal.
7. **Las macros no se ejecutan nunca.** Se conservan tal cual al guardar en `.docm` o `.pptm`, que es lo que se propone si el documento las trae. En otro formato no caben: se quita su proyecto del paquete, porque Office no abre un `.docx` con macros, y se avisa.
8. **Una diapositiva oculta se edita y se imprime, pero se salta al presentar.** Presentar (F5) muestra las páginas ya maquetadas, sin animaciones ni transiciones.

## Límites

- Las capas de Beamer (`\pause`, `<2->`) se conservan al guardar en `.tex`, pero se ve todo a la vez y no pasan a PowerPoint. Tampoco los temas, los nombres de sección ni las notas del orador.
- Las columnas de Beamer se leen una detrás de otra.
- De PowerPoint a texto seguido se pierden la posición, el fondo y las formas sin texto.
- El reparto en diapositivas calcula el alto del texto sin maquetarlo: alguna puede quedar más llena o más vacía de lo ideal.
- La maquetación fiel a Word (fuentes, interlineado, espacios y secciones) es solo de los artículos: en Beamer mandan la clase y su tema.
