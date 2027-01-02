# ADR-0061: La ayuda al escribir LaTeX sale de la propia app

- **Estado:** Vigente.
- **Fecha:** 2027-01-02

## Contexto

Quien escribe el código necesita recordar órdenes, nombres de etiquetas y claves de fuentes, y las faltas de ortografía solo se veían en las páginas. Otros editores lo resuelven con un servidor de lenguaje aparte (texlab) y un corrector externo (LanguageTool, aspell), que hay que instalar y mantener.

## Decisión

1. **No hay servidor de lenguaje.** `LatexCompletion` propone lo que ya saben el revisor (órdenes, entornos y paquetes) y el documento leído (etiquetas con su leyenda o su título, fuentes con su autor y su año, archivos de la carpeta). Una orden nueva del revisor se completa sola.
2. **El paquete se dice, no se pone.** La lista muestra el que pide una orden si falta; añadirlo sigue siendo un arreglo del revisor, para que no haya dos sitios que cambien el preámbulo. Las leyendas fuera de una figura, que no sirven sin `caption`, sí lo llevan consigo.
3. **`LatexProse` saca del código lo que alguien lee**, con los acentos ya puestos y el sitio de cada letra, y eso va al corrector de la [ADR-0029](ADR-0029-ortografia-con-hunspell.md). Ante la duda, no es prosa: los argumentos de una orden desconocida no se revisan. Una falta sin señalar molesta menos que una señal sobre el nombre de una etiqueta.
4. **Se revisa fuera del hilo de la interfaz**, con la misma pausa que el revisor, y solo los párrafos que cambiaron.
5. **Las órdenes del buscador se leen de los botones de la cinta**, no de una lista aparte: un botón nuevo se encuentra sin más.

## Límites

- Las órdenes que define un paquete que el revisor no conoce no se proponen.
- No se revisa el texto de las órdenes propias del autor ni lo que va en `\texttt`.
- El buscador no entra en las opciones de cada menú: abre el menú.
