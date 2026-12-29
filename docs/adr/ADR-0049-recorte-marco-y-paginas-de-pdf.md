# ADR-0049: Recorte, marco y páginas de un PDF en el documento

- **Estado:** Vigente. Amplía la [ADR-0028](ADR-0028-figuras-en-pdf-con-pdfium.md).
- **Fecha:** 2026-12-29

## Contexto

El recorte de una imagen ya se leía, se veía y se guardaba, pero no había con qué hacerlo. Y para poner en un trabajo una página de otro documento, con un marco que diga que no es propia, había que sacarla a una imagen con otro programa.

## Decisión

1. **El recorte es el de Word.** Son las cuatro partes que ya guardaba `ImageCrop`, así que no cambia ningún formato: `a:srcRect` en Word y PowerPoint, `trim` y `clip` en LaTeX. La imagen no pierde nada y se puede mostrar entera otra vez. Cada arrastre es un paso de Deshacer.
2. **El marco es el contorno y la sombra de la imagen** (`a:ln`, `a:effectLst`), no un recuadro aparte que se pueda separar de ella. `PictureFrame` da cinco para elegir; el que traiga un archivo con otros valores se conserva tal cual.
3. **En LaTeX el marco es una orden propia**, `\ConMarco{color}{grosor}{imagen}`, hecha con `\fcolorbox` y `xcolor`. Se define en el preámbulo solo si se usa, también en un `.tex` que ya existía. Al leer valen además `\fbox`, `\frame`, `\framebox` y `\fcolorbox` alrededor de una sola imagen. La sombra no pasa a LaTeX.
4. **Cada página de un PDF entra como una imagen centrada con su leyenda**, del estilo Descripción. Es contenido corriente: se mueve, se recorta y se borra como cualquier otra imagen.
5. **La página viaja dentro de su copia en PNG.** Word y PowerPoint no admiten un PDF como imagen, así que llevan la copia en píxeles, y en ella un bloque privado (`tsPd`) guarda el PDF de esa página, si no pasa de 4 MB. Los demás programas se saltan los bloques que no conocen. Al llevar el documento a LaTeX se escribe el PDF, y el recorte se mide sobre él.

## Límites

- Si Word o PowerPoint vuelven a comprimir las imágenes, el bloque se pierde y queda la copia en píxeles.
- Una página cifrada con contraseña no se inserta: se pide una copia sin ella.
- Dos páginas puestas lado a lado en una diapositiva salen una bajo otra en LaTeX, como el resto de sus objetos, y pueden no caber.
- No se lee `\includepdf`: se conserva como código.
- Un dibujo hecho con código de LaTeX no se recorta, porque en el `.tex` quedaría una foto en lugar de su código. Si ya venía recortado, «Mostrar entera» se lo quita. Sí puede llevar marco.
- HTML no sabe recortar: al copiar para otro programa, la imagen va ya recortada.
