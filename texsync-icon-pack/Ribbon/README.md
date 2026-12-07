<!-- SPDX-License-Identifier: Apache-2.0 -->
# Iconos de la cinta de TeXSync

El catálogo contiene 173 SVG bajo [Apache-2.0](../../LICENSE). Usa Material Symbols Outlined para los comandos con un equivalente claro. Los signos matemáticos, las variantes de fecha y otros comandos específicos conservan sus dibujos de TeXSync. La [hoja de contacto](contact-sheet.html) muestra cada icono a 16 y 24 px en claro, oscuro y alto contraste. El [inventario](inventory.json) relaciona cada símbolo del enum `ribbon::Id` con su valor, etiqueta, ubicaciones y recurso. También registra la huella SHA-256 de los archivos del prototipo usados para extraerlo.

## Uso de los recursos

- Usa 16 px en las filas compactas y 24 px en los mosaicos a escala del 100 %. Se adaptó la retícula de los originales Material de 24 px a las 16 unidades del renderizador Win32. Escala según el DPI de la ventana.
- Los iconos Material usan el color del texto. Los dibujos de TeXSync pueden usar un acento semántico. El inventario registra el tono de la primera ubicación y los tonos de las demás apariciones en `locations`.
- Los SVG incluyen colores de presentación para el modo claro. Los navegadores que admiten CSS en SVG aplican las variantes de oscuro y alto contraste. Un renderizador nativo puede resolver cada forma mediante `data-ink="base"` o `data-ink="accent"`; `data-solid="true"` identifica las formas rellenas. Las paletas exactas están en [build.mjs](build.mjs).
- En alto contraste, ambas tintas toman el color de texto que corresponda al fondo del control. Por ejemplo, usa `COLOR_WINDOWTEXT` sobre `COLOR_WINDOW` y `COLOR_HIGHLIGHTTEXT` sobre `COLOR_HIGHLIGHT`. Las diferencias entre acciones, como aumentar y reducir sangría, se conservan en su geometría.
- `GroupButton` es el recurso común para los grupos contraídos cuyo ID se calcula como `GroupButton + índice`. `Fold` y `ExpandRibbon` cubren los dos estados del mismo control.
- Los siete IDs de campos, paneles y marcadores internos tienen `svg: null`. La sección `menus` registra también las opciones que el prototipo declara como `NoCommand`. Los iconos de pestaña, selectores, estilos y muestras de tema están disponibles para uso opcional junto a sus etiquetas.

## Procedencia de Material Symbols

El [manifiesto de Material Symbols](material-symbols.json) lista el nombre de origen por comando, la revisión exacta y los trazados normalizados. Los originales se encuentran en `symbols/web/<nombre>/materialsymbolsoutlined/<nombre>_24px.svg` de esa revisión. [Repositorio y licencia de Google](https://github.com/google/material-design-icons/blob/10ecc14790612ca8fd164e3f4ffe9c16fc50d5b7/LICENSE)

## Reproducir la hoja y los SVG

Desde esta carpeta, con Node.js, ejecuta `node build.mjs`. Las fuentes vectoriales son [material-symbols.json](material-symbols.json) y [glyphs.mjs](glyphs.mjs). Ejecuta `node build.mjs --check` para verificar el mapeo por comando, el contraste de la paleta y que los recursos coincidan con sus fuentes.

Para actualizar el inventario desde el prototipo, ejecuta `node build.mjs --snapshot <ruta-a-native>`, donde esa carpeta contiene `Ribbon.h` y `Preview.cpp`. Si cambia el conjunto de IDs con iconos, actualiza a la vez el catálogo vectorial.
