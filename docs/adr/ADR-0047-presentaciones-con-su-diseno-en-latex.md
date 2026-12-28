# ADR-0047: Las presentaciones conservan su diseño en LaTeX

- **Estado:** Vigente.
- **Fecha:** 2026-12-28

## Contexto

Al pasar de PowerPoint a LaTeX se conservaban el texto, las tablas y las gráficas, pero no los fondos, los colores ni el sitio de cada cosa. Beamer coloca el texto uno debajo del otro, y PowerPoint pone cada objeto donde se quiera.

## Decisión

1. **Una presentación con diseño se escribe en Beamer con cada objeto en su sitio**, en una página del tamaño de la diapositiva: `\begin{objeto}[opciones]{x}{y}{ancho}{alto}`, con las medidas en puntos (`bp`) desde la esquina de arriba a la izquierda. El entorno se define en el propio archivo, con TikZ: no hace falta ningún paquete de TeXSync.
2. **Lo que se repite tiene nombre.** `\estiloobjeto{titulo}{…}` es el aspecto de los títulos y `\nuevofondo{fondo1}{…}`, un fondo; cada diapositiva dice cuál lleva con `\fondo{fondo1}`. Cambiarlos ahí cambia todas las diapositivas.
3. **Una sin diseño** (blanca, sin colores) sigue saliendo con las órdenes corrientes de Beamer.
4. **Al abrir ese `.tex` se ve como la presentación de PowerPoint** (`SlideObjectsReader`): el mismo documento colocado, que se edita y se guarda como PowerPoint con sus títulos y sus fondos. Lo que se escribe en un `frame` sin decir dónde va, su título y su texto, se coloca donde los de las demás.
5. **Al guardar solo se reescriben las diapositivas que cambiaron** (`PlacedSourceWriter`); las demás quedan byte por byte.

## Consecuencias

- Las gráficas y los dibujos sin equivalente pasan como imagen, y de vuelta en PowerPoint siguen siendo imagen.
- Los degradados llevan solo su primer y su último color. Las sombras, los brillos y las animaciones no pasan.
- Con pdfLaTeX sale el mismo diseño con la letra de LaTeX; con LuaLaTeX o XeLaTeX, con la de la presentación si está instalada.
- Un Beamer escrito a mano, sin `objeto`, se sigue leyendo como hasta ahora.
