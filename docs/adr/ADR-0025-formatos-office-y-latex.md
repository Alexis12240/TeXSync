# ADR-0025: Excel, PowerPoint y LaTeX sobre el modelo, con un módulo OOXML compartido

- **Estado:** Vigente para PowerPoint y LaTeX, con el punto 4 cambiado (ver «Cambio del 2026-12-22»); Excel sigue como propuesta. Amplía la [ADR-0020](ADR-0020-traductor-docx-hibrido.md) y la [ADR-0024](ADR-0024-ecuaciones-latex-y-ratex.md). Cambia las fronteras de `AGENTS.md` § 2.
- **Fecha:** 2026-12-20
- **Estudio:** [estudio-open-xml-sdk.md](../estudio-open-xml-sdk.md)

## Contexto

TeXSync solo tiene el formato Word. Para abrir y guardar Excel y PowerPoint, y para traducir a LaTeX y desde LaTeX, hacen falta formatos nuevos. El SDK de Open XML (`DocumentFormat.OpenXml` 3.5.1, MIT, compatible con AOT) cubre SpreadsheetML y PresentationML con las mismas clases tipadas y el mismo validador que ya usa `Formats.Docx`. No dibuja, no calcula fórmulas y no traduce entre formatos.

`Formats.Docx` contiene código que no es de Word sino de OOXML: el índice del paquete y sus relaciones, los espacios de nombres en ámbito, el escape, las unidades, el tema, DrawingML y la traducción OMML ↔ LaTeX con su tabla de símbolos. PowerPoint lo necesita igual: sus ecuaciones son OMML y sus formas, DrawingML. La regla «un formato no depende de otro» impide que `Formats.Pptx` use `Formats.Docx`, y duplicar el código rompe «una sola ruta por responsabilidad».

El modelo (`Document`) es un documento de flujo. Una hoja es una cuadrícula dispersa y una presentación son páginas fijas con objetos en posiciones absolutas.

## Decisión

1. **Módulo compartido `TeXSync.Formats.OpenXml`.** Depende de `TeXSync.Model` y `DocumentFormat.OpenXml`. Contiene la infraestructura OOXML común: paquete, relaciones, partes nuevas, espacios de nombres en ámbito, escape, unidades, tema, DrawingML y OMML ↔ LaTeX. No es un formato: no abre ni guarda archivos y no depende de ningún `TeXSync.Formats.*`. El código se mueve desde `Formats.Docx` sin cambiar su comportamiento cuando llegue el segundo formato OOXML (Pptx), no antes.
2. **Formatos nuevos.**
   - `TeXSync.Formats.Pptx` y `TeXSync.Formats.Xlsx` dependen de `Model`, `Formats.OpenXml` y `DocumentFormat.OpenXml`.
   - `TeXSync.Formats.Docx` pasa a depender también de `Formats.OpenXml`.
   - `TeXSync.Formats.Latex` depende solo de `Model`: las ecuaciones ya están en LaTeX en el modelo.
3. **Misma estrategia de fidelidad que Word (ADR-0019 y ADR-0020).**
   - `sheetN.xml`, `slideN.xml` y el `.tex` se leen en una pasada (`XmlReader` o el lector de TeX) con rangos de caracteres por nodo.
   - Lo no editado se escribe byte a byte.
   - Solo los fragmentos ricos y pequeños (estilos, tema, propiedades de forma, maquetas y patrones) se interpretan con clases tipadas del SDK.
   - El DOM del SDK y su empaquetador no se usan en tiempo de ejecución.
   - Lo que no se modela se conserva como `PreservedBlock` o `PreservedInline`.
4. **Raíces nuevas en el modelo.** Una raíz común mínima (`Content`, con `Source` y `Resources`) de la que derivan:
   - `Document` (el actual).
   - `Presentation` (diapositivas con objetos en marcos absolutos y rol de marcador de posición).
   - `Workbook` (hojas con filas dispersas, celdas con valor, estilo y texto de fórmula).

   Reutilizan `Paragraph`, `Table`, `Image`, `Equation`, `Shape`, `Origin` y `ResourceSet`. `Document` no recibe campos de Excel ni de PowerPoint.
5. **Las fórmulas de Excel no se calculan** en esta decisión. Se guarda la fórmula y su último valor. Si una edición puede afectarlas, se marca `fullCalcOnLoad` para que Excel o LibreOffice recalculen al abrir.
6. **LaTeX se traduce siempre desde el modelo y hacia el modelo.** Exportar un Word, un PowerPoint (Beamer) o un rango de Excel a LaTeX es `XFile.Open` → modelo → `LatexFile.Write`. LaTeX se lee como un subconjunto; un comando o entorno desconocido se conserva literal.
7. **`TeXSync.Rendering`** añade una vista de diapositiva y una vista de cuadrícula, siempre desde el modelo.
8. **`ArchitectureTests`** añade una regla por módulo nuevo y otra que prohíbe a `Formats.OpenXml` referenciar cualquier `TeXSync.Formats.*`. Al aceptarse esta ADR, la tabla de `AGENTS.md` § 2 se actualiza en el mismo cambio.

## Cambio del 2026-12-22: PowerPoint sin otra raíz en el modelo

El punto 4 pedía una raíz `Presentation`. Al hacerlo, cada pieza que ya funciona (editor, historial, cursor, selección, formas, tablas, gráficos, portapapeles, paginado, impresión y PDF) habría necesitado una segunda versión para la otra raíz. Se usa el mismo `Document`:

- Cada diapositiva es un **párrafo ancla** sin texto en su propia sección, y sus objetos son formas que flotan respecto a la página. `Slides` (en `Model`) es la única puerta: crear, añadir, duplicar, mover y quitar diapositivas, y saber si un documento las tiene (`ArePlaced`).
- La página lleva lo que va detrás de los objetos (`PageSetup.Slide`: el fondo y los dibujos de la maqueta y del patrón), que se ve pero no se edita. El documento lleva sus maquetas (`SlideLayouts`), para crear diapositivas.
- `Slides.Settle` mantiene la regla «todo está en un objeto» tras cada edición: lo escrito fuera pasa a un cuadro de texto, y una tabla o imagen insertada dentro de un texto sale a la diapositiva.
- Un nivel de texto de PowerPoint es un estilo de párrafo. Los estilos guardan la herencia ya resuelta (tema, patrón, maqueta, forma), y al guardar solo se escribe lo que difiere de ella.

`Slides.ArePlaced` es la única distinción que hacen el editor, el dibujo y la app. Las hojas de Excel no caben en este modelo y siguen pendientes de su raíz.

**Qué se conserva.** Sin cambios, el archivo sale idéntico. Al editar cambia solo `slideN.xml`, y dentro de él, el fragmento editado. Animaciones, transiciones, notas, comentarios, patrones y maquetas no se tocan. Si se borra un objeto se quitan sus animaciones, y si se quita una diapositiva, las partes que solo usaba ella.

**Límites.** No se editan el patrón, las maquetas ni las notas. Un SmartArt sin su dibujo guardado no se ve, aunque se conserva. Cambiar el tamaño de las diapositivas no reescala lo que hay en ellas. No hay animaciones ni presentación a pantalla completa.

## Consecuencias

- PowerPoint y Word comparten una sola traducción de ecuaciones y una sola lectura de DrawingML y del tema.
- La exportación a LaTeX (`Formats.Latex`, solo escritura) puede empezar ya: no depende de los puntos 1 y 4.
- El banco de fidelidad se amplía a `.xlsx`, `.pptx` y `.tex`, con la misma condición: ningún cambio baja el número de archivos sin pérdidas ni añade errores de esquema.
- Hay que medir el tamaño del ejecutable AOT al añadir cada formato: las clases tipadas del SDK que se usen entran en el binario. Según la [medición](../compatibilidad-general.md#tamaño-con-native-aot), los fragmentos de los tres formatos suman unos 3,7 MB sobre un ejecutable base. Interpretar partes raíz enteras (`Worksheet`, `SlideLayout`) o recorrer el DOM suma unos 17 MB, así que en tiempo de ejecución **solo se interpretan fragmentos**.
- El orden de los hijos y la validación de lo regenerado se resuelven con el SDK de forma general (`AddChild`, `Validate(OpenXmlElement)`), no con listas por formato ([compatibilidad-general.md](../compatibilidad-general.md)).
- La herencia de PowerPoint (patrón → maqueta → diapositiva), las ecuaciones con imagen de reserva en `mc:AlternateContent` y las fórmulas sin calcular son los riesgos principales. Se empieza en solo lectura.
- Quedan para decisiones aparte:
  - Calcular fórmulas en la app.
  - Importar los binarios antiguos (`.doc`, `.xls`, `.ppt`).
  - Compilar `.tex` a PDF.
  - Editar el mismo documento a la vez en Word y en LaTeX (qué instantánea manda al guardar).

## Alternativas descartadas

- **Duplicar OMML ↔ LaTeX y DrawingML en cada formato:** rompe «una sola ruta por responsabilidad».
- **Permitir que `Formats.Pptx` dependa de `Formats.Docx`:** rompe la regla 2 y acopla PowerPoint a Word.
- **Llevar OMML ↔ LaTeX al modelo:** el modelo no puede conocer XML.
- **Usar ClosedXML o ShapeCrawler como formato:** cargan el DOM y reescriben el paquete, lo que es incompatible con la copia byte a byte y con documentos grandes.
- **Meter hojas y diapositivas en `Document.Blocks`:** obligaría a toda la app a distinguir casos y llenaría el modelo de flujo de campos que no le corresponden.
