# ADR-0020: Traductor de Word híbrido y renderizado de páginas

- **Estado:** Vigente. Amplía la [ADR-0019](ADR-0019-stack-dotnet-avalonia.md) (punto 5).
- **Fecha:** 2026-12-07

## Contexto

El paso 2 hace editables las tablas, las imágenes y la configuración de página, y la interfaz debe mostrar el documento como páginas reales. Interpretar a mano `w:tblPr`, `w:tcPr`, `w:drawing`, `w:sectPr` o `styles.xml` exige reimplementar cientos de elementos, valores por defecto y variantes del esquema que el SDK oficial de OpenXML ya modela con clases tipadas.

Cargar el documento entero con el DOM del SDK sigue descartado: ocupa memoria proporcional al documento y reserializa el XML, lo que rompe la copia byte a byte de la ADR-0019.

## Decisión

1. **Lectura híbrida.** `TeXSync.Formats.Docx` sigue recorriendo `document.xml` en una sola pasada con `XmlReader` y guardando rangos de caracteres por nodo. Solo los fragmentos con estructura rica se interpretan sueltos con las clases tipadas de `DocumentFormat.OpenXml`: `w:tblPr`, `w:tblGrid`, `w:tcPr`, `w:drawing`, `w:sectPr` y la parte `styles.xml`. Cada fragmento lleva los espacios de nombres en ámbito (`Namespaces`) para leerse sin el documento.
2. **Escritura mínima.** Al guardar un nodo editado se comparan los valores modelados al importar (instantánea) con los actuales y solo se reescriben las propiedades que cambiaron; las no modeladas quedan intactas. En `w:drawing` solo se sustituyen los números de `wp:extent`, `a:ext` y `wp:posOffset`/`wp:align`.
3. **Fronteras.** `Formats.Docx` puede depender de `TeXSync.Model` y de `DocumentFormat.OpenXml`, y de nada más. El modelo sigue sin dependencias.
4. **Renderizado propio.** El nuevo módulo `TeXSync.Rendering` depende de `TeXSync.Model` y de Avalonia, nunca de un formato. Pagina el documento a tamaño real con sus márgenes, aplica los estilos resueltos y dibuja tablas con bordes e imágenes en su tamaño y posición. `TeXSync.App` lo usa en lugar de un `StackPanel` de texto.

## Consecuencias

- Tablas, celdas combinadas, bordes, imágenes en línea y flotantes y la página se editan sin perder bytes del resto. El banco de fidelidad sigue en 116 de 116 documentos sin pérdidas y sin errores de esquema nuevos.
- El SDK de OpenXML pasa a ser dependencia en tiempo de ejecución de `Formats.Docx` (antes solo del banco y las pruebas). Es compatible con Native AOT.
- El renderizador pagina por bloques y por líneas, con métricas de Avalonia; no reproduce aún el ajuste de texto alrededor de objetos flotantes, encabezados y pies de página ni secciones múltiples.

## Ampliación: documentos nuevos (2026-12-19)

Un documento creado desde cero no tiene instantánea y el escritor solo sabe guardar sobre una. En lugar de una segunda ruta de escritura, `DocxFile.New` sintetiza un paquete mínimo (`BlankPackage`: `[Content_Types].xml`, relaciones, `document.xml` con un párrafo vacío y la página pedida, `styles.xml` con los estilos integrados de Word más usados y `settings.xml` sin modo de compatibilidad) y lo importa como cualquier archivo. Así el documento nuevo tiene instantánea, se edita con las mismas herramientas y se guarda por la misma ruta; las partes que falten (numeración, encabezados, imágenes) las crea el escritor como en un documento abierto. El tamaño de papel lo elige la interfaz según la región (`PageSetup.ForRegion`: Carta o A4). No cambia ninguna frontera.
