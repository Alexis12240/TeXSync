# ADR-0038: Los dibujos los hace LaTeX y viajan con su código

- **Estado:** Vigente. Amplía la [ADR-0033](ADR-0033-articulos-y-presentaciones.md) con las columnas de Beamer.
- **Fecha:** 2026-12-24

## Contexto

TikZ, pgfplots, circuitikz, forest, chemfig y muchos otros paquetes son programas: imitarlos uno a uno no tiene fin y nunca quedaría igual. Hasta ahora se veía su código como texto, también al pasar a Word o PowerPoint, y al volver a LaTeX ya no era un dibujo.

## Decisión

1. **LaTeX hace solo los trozos que TeXSync no sabe dibujar.** `LatexReader` los encuentra (entornos conocidos, órdenes, macros del documento que dibujan) y `TexDrawings`, en la app, los compila juntos: cada uno en una página de su tamaño. El resto del documento no espera a LaTeX.
2. **El resultado es una imagen en PDF**, guardada por la huella de su código, su preámbulo, su ancho y sus datos. Si nada cambia, no se compila otra vez, tampoco en otra sesión. Los que llevan noventa días sin usarse se borran.
3. **La imagen recuerda su código** (`LatexDrawing`) y lo que necesita del preámbulo: paquetes, bibliotecas, estilos, colores, macros y tablas de datos.
4. **A Word y PowerPoint va como PNG con el código dentro**, en un bloque de texto del propio archivo que Office no toca. Al volver a LaTeX se escribe el código. Si allí cambió de tamaño, se escribe con ese tamaño.
5. **Un entorno desconocido solo se cambia por su dibujo si compila sin errores**; si no, sigue como texto. Un dibujo seguro que falla deja un recuadro que lo dice.
6. **Hacer un dibujo no es editar**: no entra en el historial ni marca el documento como cambiado.
7. **Compila sin `shell-escape`** y en una carpeta temporal. Lo que pide fuentes del sistema va con XeLaTeX, porque LuaLaTeX puede ejecutar programas.
8. **Las columnas de Beamer** (`SlideColumn`) se ven y se guardan en PowerPoint unas al lado de otras. Al volver, dos o tres objetos a la misma altura son columnas.
9. **Un artículo al que se le cambia la clase a `beamer`** y no tiene diapositivas da una por cada sección, como al convertirlo, aunque LaTeX no lo haría.

## Consecuencias

- Sin LaTeX instalado se ve un recuadro en su sitio; el código no se pierde.
- En Word y PowerPoint el dibujo es una imagen: se mueve y se cambia de tamaño, pero sus partes se editan en LaTeX.
- Si otro programa vuelve a comprimir la imagen, pierde el código y vuelve como imagen.
- Un dibujo pequeño dentro de un renglón queda en su propio renglón en PowerPoint, que no tiene imágenes dentro del texto.
- De los temas de Beamer solo llega el color de los títulos; las barras, los fondos y las notas del orador, no.
- Los paquetes que falten los agrega el LaTeX pequeño de TeXSync ([ADR-0039](ADR-0039-latex-pequeno.md)). Si no hay red, el dibujo queda pendiente y se intenta otra vez cuando los haya.
