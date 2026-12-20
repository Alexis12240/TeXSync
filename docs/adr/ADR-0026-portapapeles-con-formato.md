# ADR-0026: Portapapeles con formato, HTML y RTF propios

- **Estado:** Vigente. Añade los módulos `TeXSync.Formats.Html` y `TeXSync.Formats.Rtf` a las fronteras de la [ADR-0019](ADR-0019-stack-dotnet-avalonia.md).
- **Fecha:** 2026-12-20

## Contexto

Copiar y pegar solo llevaba texto: al pegar se perdían negrita, fuente, estilos, listas, tablas e imágenes, también dentro del mismo documento. Pegar desde Word o desde un navegador es además lo primero que hace quien llega de Word. Esos programas intercambian el formato por el portapapeles como HTML (CF_HTML en Windows) y RTF. Sin WebView ni motores externos, hace falta un lector propio.

## Decisión

1. **El trozo copiado es del modelo.** `Clipping` (en `TeXSync.Model`) son bloques con los estilos, listas e imágenes del documento de origen y su `Source`. `Document.Copy` y `Document.Paste` son ediciones puras: pegar trae las listas e imágenes que faltan, y un estilo que el destino no tiene pasa a formato directo («Mantener formato de origen»).
2. **Orígenes solo en el mismo archivo.** Al pegar en el mismo archivo (misma `Source`; la de un encabezado o pie es la de su parte) se conservan los orígenes de párrafos, texto, tablas y ecuaciones, que el escritor repite como copia. Lo que lleva identificadores únicos (dibujos, marcadores, comentarios, cambios controlados, controles) se escribe nuevo o queda en su texto. Desde otro archivo, ningún origen vale.
3. **Dentro de TeXSync, sin serializar.** `DocumentView` pone en el portapapeles el texto, el `Clipping` en un formato «en proceso» de Avalonia (todas las ventanas comparten proceso) y, si la app lo da, el HTML. Al pegar prefiere el `Clipping`, luego el HTML, luego el RTF y por último el texto.
4. **Formas como dibujos nuevos.** Una forma, cuadro de texto o grupo pegado pierde su origen y los de su texto: el escritor de Word la rehace desde su elemento original, con otro identificador de dibujo y el texto reescrito. Si no se leyó de la parte donde se escribe (viene de otro archivo o de un encabezado), sus imágenes se enlazan a los recursos del destino y se quitan las demás relaciones (rellenos de imagen, vínculos), que allí no existen.
5. **Bloques de celdas.** Con la selección en varias celdas, se copia una tabla con solo esas filas y columnas. Pegada sola dentro de una tabla, sobrescribe el contenido, el sombreado y la alineación de las celdas desde la del cursor, como «Sobrescribir celdas» de Word: la tabla conserva su estructura y sus bordes, se añaden filas si faltan y lo que pasa del borde derecho no entra.
6. **HTML en `TeXSync.Formats.Html`**, que solo depende del modelo: un lector de una pasada sin árbol (párrafos, títulos, listas de la web y de Word, formato de letra, tablas con celdas combinadas, imágenes `data:` o de archivos locales, nunca de la red) y un escritor sencillo con el formato resuelto. La vista no lo conoce: la app le pasa las dos funciones.
7. **RTF en `TeXSync.Formats.Rtf`**, que solo depende del modelo y solo lee: un analizador de una pasada (grupos, palabras de control y texto) que entiende páginas de códigos y `\u`, estilos de título (por nombre o nivel de esquema), listas de Word (`\ls`) y de WordPad (`\pn`), formato de letra y de párrafo, tablas (`\trowd`, `\cellx`, combinaciones y sombreado) e imágenes PNG y JPEG; se salta encabezados, notas, códigos de campo, objetos y formas. Los estilos de título que traen el HTML y el RTF son los del modelo (`StyleSheet.Headings`).

## Consecuencias

- Una instancia de TeXSync en otro proceso recibe el HTML, no el `Clipping`: pierde lo que el HTML no expresa (estilos por nombre, ecuaciones como LaTeX editable).
- Las tablas anidadas de un RTF quedan como párrafos de la celda de fuera, y sus formas e imágenes EMF o WMF no se traen.
- TeXSync no escribe RTF: los programas que solo leen RTF reciben el texto.
- Una forma pegada desde otro archivo pierde los rellenos de imagen y los vínculos que tuviera; su texto pierde lo que el modelo aún no edita (marcadores, comentarios).
- Pegar celdas no ofrece aún las otras opciones de Word (anidar la tabla, insertar filas).
