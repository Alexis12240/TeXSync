# ADR-0026: Portapapeles con formato y HTML propio

- **Estado:** Vigente. Añade el módulo `TeXSync.Formats.Html` a las fronteras de la [ADR-0019](ADR-0019-stack-dotnet-avalonia.md).
- **Fecha:** 2026-12-20

## Contexto

Copiar y pegar solo llevaba texto: al pegar se perdían negrita, fuente, estilos, listas, tablas e imágenes, también dentro del mismo documento. Pegar desde Word o desde un navegador es además lo primero que hace quien llega de Word. Esos programas intercambian el formato por el portapapeles como HTML (CF_HTML en Windows) y RTF. Sin WebView ni motores externos, hace falta un lector propio.

## Decisión

1. **El trozo copiado es del modelo.** `Clipping` (en `TeXSync.Model`) son bloques con los estilos, listas e imágenes del documento de origen y su `Source`. `Document.Copy` y `Document.Paste` son ediciones puras: pegar trae las listas e imágenes que faltan, y un estilo que el destino no tiene pasa a formato directo («Mantener formato de origen»).
2. **Orígenes solo en el mismo archivo.** Al pegar en el mismo archivo (misma `Source`; la de un encabezado o pie es la de su parte) se conservan los orígenes de párrafos, texto, tablas y ecuaciones, que el escritor repite como copia. Lo que lleva identificadores únicos (dibujos, marcadores, comentarios, cambios controlados, controles) se escribe nuevo o queda en su texto. Desde otro archivo, ningún origen vale.
3. **Dentro de TeXSync, sin serializar.** `DocumentView` pone en el portapapeles el texto, el `Clipping` en un formato «en proceso» de Avalonia (todas las ventanas comparten proceso) y, si la app lo da, el HTML. Al pegar prefiere el `Clipping`, luego el HTML y por último el texto.
4. **HTML en `TeXSync.Formats.Html`**, que solo depende del modelo: un lector de una pasada sin árbol (párrafos, títulos, listas de la web y de Word, formato de letra, tablas con celdas combinadas, imágenes `data:` o de archivos locales, nunca de la red) y un escritor sencillo con el formato resuelto. La vista no lo conoce: la app le pasa las dos funciones.

## Consecuencias

- Una instancia de TeXSync en otro proceso recibe el HTML, no el `Clipping`: pierde lo que el HTML no expresa (estilos por nombre, ecuaciones como LaTeX editable).
- RTF queda pendiente: lo que solo se ofrece como RTF se pega como texto.
- Las formas y cuadros de texto aún no viajan; se pegan sin ellas.
