# Compatibilidad general, sin parches

- **Fecha:** 2026-12-20
- **Continúa:** [estudio-open-xml-sdk.md](estudio-open-xml-sdk.md) y la [ADR-0025](adr/ADR-0025-formatos-office-y-latex.md) (Propuesta).
- **Pregunta:** ¿cómo lograr que TeXSync sea compatible con Word, Excel, PowerPoint y LaTeX mediante mecanismos **generales** y no con arreglos caso por caso, sin perder ligereza ni fluidez?

## 1. Resumen

Hoy la compatibilidad de Word descansa en parte en listas y reglas escritas a mano. Con Excel y PowerPoint, esas listas se multiplicarían por diez. Las pruebas de esta investigación muestran que el SDK de Open XML trae, en su API pública, dos piezas que sustituyen esas listas de forma general:

1. **`OpenXmlCompositeElement.AddChild(hijo, throwOnError)`** inserta un hijo **en el orden del esquema**. Probado en `w:rPr`, `w:pPr` y `x:worksheet`: ordena bien, conserva los elementos de extensión (`w14:ligatures`) y rechaza sin excepción los elementos que no conoce.
2. **`OpenXmlValidator.Validate(OpenXmlElement)`** valida **un fragmento suelto**, sin cargar el paquete.

Con esas dos piezas, más otros cinco mecanismos comunes, cada formato nuevo hereda la compatibilidad en lugar de reimplementarla. Los siete mecanismos son orden del esquema, validación de lo editado, compatibilidad de marcado (`mc:`), cascada de propiedades, tema y colores, sustitución de fuentes y medición con corpus. Las pruebas de rendimiento (§ 4) muestran que el coste es despreciable si se aplican **solo a lo editado** y con caché.

## 2. Qué hay hoy escrito a mano

| Dónde | Qué | Problema |
| --- | --- | --- |
| `WordNames.cs` | Seis tablas de orden de hijos (`RunPropertyOrder`, `ParagraphPropertyOrder`, `TablePropertyOrder`, `CellPropertyOrder`, `SectionPropertyOrder`, `BorderOrder`). | Copias del esquema, incompletas por diseño: un hijo que no está en la lista cae en un sitio arbitrario. Excel y PowerPoint necesitarían decenas más. |
| `DocxWriter.cs` | `BeforeHyphenation`, `BeforeEvenAndOdd`: ~50 nombres de `settings.xml` para saber dónde insertar dos ajustes. | El mismo problema, con otra forma. |
| `DocxRepair.cs` | `StyleOrder` y reparaciones con expresiones regulares (`smartTag`, `tblGrid` ausente, `start`/`end` → `left`/`right`, identificadores VML). | Cada defecto encontrado en el corpus es una regla nueva. Las regex sobre XML son frágiles. |
| `Shapes.cs` | Colores del tema, `schemeClr`, `lumMod`/`lumOff` y grosores de línea del tema. | Correcto, pero solo para formas de Word. PowerPoint y Excel usan exactamente el mismo DrawingML. |
| `StyleReader.cs` | Aplanado de la herencia de estilos de Word. | Es una cascada de propiedades. PowerPoint tiene una de siete niveles y Excel, otra más corta. |
| `PageLayout.cs` | `DefaultFont = "Times New Roman"` y fuentes pedidas por nombre al sistema. | En Linux y macOS no existen Calibri, Cambria ni Aptos, y el texto se reacomoda distinto que en Word. |

No es mal código: resolvió casos reales con la vara correcta (el banco de fidelidad). La propuesta es sustituir las **listas** por **mecanismos**, sin tocar la estrategia de fragmentos y huellas, que es la que da la ventaja de ligereza.

## 3. Los siete mecanismos generales

Todos viven en un solo sitio, el módulo compartido `TeXSync.Formats.OpenXml` de la ADR-0025, salvo la sustitución de fuentes, que es de `Rendering`. Mientras ese módulo no exista, empiezan en `Formats.Docx` y se mueven después sin cambios.

### M1. Orden del esquema con el SDK como oráculo

El escritor sigue usando `XElement` sobre el fragmento editado, porque es 2,5 veces más rápido que pasar por clases tipadas (§ 4). Lo único que cambia es quién decide el orden de los hijos:

```csharp
// Una sola implementación para Word, Excel y PowerPoint.
internal static class SchemaOrder
{
    // Compara dos hijos de un padre según el esquema. Se calcula con el SDK una vez por (padre, a, b) y se guarda en caché.
    public static int Compare(XName parent, XName a, XName b);
    // Inserta o sustituye un hijo en su sitio. Si el SDK no conoce el hijo (extensión nueva), queda donde estaba.
    public static void Set(XElement parent, XName child, XElement? value);
}
```

El oráculo construye el padre tipado vacío, añade `a` y `b` con `AddChild` y mira en qué orden quedaron. Con eso desaparecen las seis tablas de `WordNames`, las dos listas de `settings.xml` y `StyleOrder`, y Excel y PowerPoint no necesitan ninguna. Probado: `w:pPr` con `jc, spacing, pStyle, rPr, keepNext` (inválido según el validador) queda como `pStyle, keepNext, spacing, jc, rPr` (válido). Un `x:worksheet` con `mergeCells, sheetData, cols` queda como `cols, sheetData, mergeCells` (válido).

### M2. Validación solo de lo editado, al guardar

`Validate(OpenXmlElement)` permite validar cada fragmento **regenerado** (nunca los copiados byte a byte) antes de escribirlo:

- Si el error es de **orden**, se repara con M1 de forma general.
- Si es otro (atributo obligatorio, valor fuera de rango), en una compilación de desarrollo falla una aserción con la ruta y la descripción. En la versión publicada se registra y se escribe igualmente: TeXSync no debe negarse a guardar.

Las reparaciones de `DocxRepair` sobre **defectos del archivo original** que Word tolera siguen siendo necesarias, pero se escriben sobre el fragmento tipado y no con regex sobre texto. El banco de fidelidad sigue validando el paquete entero, como hoy.

### M3. Compatibilidad de marcado (`mc:AlternateContent`) en un solo sitio

Word la usa para formas (`wps`/`wpg` con VML de reserva), PowerPoint para ecuaciones (`a14:m` con imagen de reserva, documentado en [MS-ODRAWXML](https://learn.microsoft.com/en-us/openspecs/office_standards/ms-odrawxml/853b19c7-68a9-4f9a-a2ae-5e6cb0d02e62)) y los tres para extensiones nuevas. La regla general es la misma en todos los casos:

1. **Al leer:** elegir el primer `mc:Choice` cuyos `Requires` se entienden; si no hay ninguno, usar `mc:Fallback`.
2. **Al no editar:** copiar el bloque entero byte a byte, como ahora.
3. **Al editar:** regenerar la `Choice` entendida y regenerar su reserva si hay generador (el VML de `Vml.cs`). Si no lo hay, escribir una reserva mínima en texto: nunca dejar una reserva que muestre algo distinto de la `Choice`.

`mc:Ignorable` y `mc:ProcessContent` se respetan copiando los atributos de la etiqueta de apertura, como ya se hace con `rsid` y `paraId`.

### M4. Una cascada de propiedades para los tres formatos

Word, PowerPoint y Excel resuelven el formato con la misma idea: capas ordenadas de propiedades, donde la primera que define un valor gana.

| Formato | Capas, de mayor a menor prioridad |
| --- | --- |
| Word | Formato directo del run, estilo de carácter, estilo de párrafo con su cadena `basedOn` y `docDefaults`. |
| PowerPoint | `rPr`/`pPr` del texto, `lstStyle` de la forma, `lstStyle` del marcador en la maqueta y en el patrón, `p:txStyles` del patrón (`titleStyle`, `bodyStyle`, `otherStyle`), `p:defaultTextStyle` de la presentación y fuentes y colores del tema. El nivel lo elige `lvl` (`lvl1pPr`…`lvl9pPr`). |
| Excel | `cellXfs` de la celda, su `cellStyleXfs` y los valores por defecto del libro. |

Implementación general: un `PropertyCascade<T>` que recibe capas ya interpretadas (fragmentos tipados del SDK convertidos a valores del modelo) y devuelve el valor efectivo con su procedencia. La procedencia permite que el escritor sepa si un cambio va en el formato directo o en un estilo. Hoy `StyleReader` hace este trabajo para Word; se generaliza al llegar PowerPoint.

El **emparejamiento de marcadores** de PowerPoint también es una regla, no una lista: el marcador de la diapositiva busca en la maqueta primero por `idx` y luego por `type`, y el de la maqueta busca en el patrón por `type`. El tipo por defecto es `obj`.

### M5. Tema y colores comunes

Un solo lector de `a:theme` con las clases tipadas del SDK y un solo resolvedor de colores. Cubre `srgbClr`, `schemeClr` con `clrMap`, `sysClr` y `prstClr`, y los modificadores `lumMod`, `lumOff`, `tint`, `shade`, `alpha`, `satMod`… aplicados en orden. Sale de `Shapes.cs` tal cual y lo usan las formas de Word, las diapositivas y los rellenos y gráficos de Excel.

### M6. Sustitución de fuentes con métricas compatibles

Es la causa general más grande de que un documento «se vea distinto» y no depende del formato. Si falta una fuente, otra con **los mismos anchos de carácter** conserva los saltos de línea y de página:

| Fuente de Office | Sustituta libre con métricas compatibles | Licencia |
| --- | --- | --- |
| Calibri | Carlito | OFL-1.1 |
| Cambria | Caladea | Apache-2.0 (comprobar) |
| Arial, Times New Roman, Courier New | Liberation Sans, Serif y Mono 2.x | OFL-1.1 |
| Consolas | Inconsolata (aproximada) | OFL-1.1 |
| Aptos (predeterminada en Office desde 2023) | No hay una sustituta libre con métricas compatibles confirmada. LibreOffice propuso Source Sans; existe *Akasia* (OFL), sin verificar. | — |

LibreOffice usa este mismo mapeo desde 2013 (`VCL.xcu`; [Debian](https://wiki.debian.org/SubstitutingCalibriAndCambriaFonts)). Propuesta:

- Una tabla de sustitución en `Rendering`, aplicada solo cuando el sistema no tiene la fuente pedida.
- Además, leer las **fuentes incrustadas** del `.docx` (`w:embedRegular`, ofuscadas con la clave del GUID), que ganan a cualquier sustituta.
- La tabla es un dato, no código por caso.
- Las fuentes se incluirían completas mientras dure el desarrollo (memoria del proyecto: no recortar recursos hasta el final). Suman unos pocos MB y conviene decidir si van en el instalador o se descargan aparte.

### M7. Medir la compatibilidad, no suponerla

El banco de fidelidad ya mide «sin pérdidas» y «sin errores de esquema» en Word. Para que la compatibilidad sea general hacen falta más archivos y más métricas:

- **Corpus libres:**
  - El `test-data/` de [Apache POI](https://apache.googlesource.com/poi/+/refs/heads/trunk/test-data), con las carpetas `spreadsheet/`, `slideshow/` y `document/` (hoy `corpus/` solo trae sus `.docx`).
  - Los documentos de prueba de LibreOffice (`sw/qa`, `sc/qa`, `sd/qa`), cada uno nacido de un error real. Licencia MPL-2.0, por comprobar.
  - Los archivos de prueba del SDK (MIT).
  - Para LaTeX, unos cientos de artículos de arXiv con licencia **CC BY**, filtrados por OAI-PMH. El bucket de S3 no trae licencias y la mayoría de artículos no son redistribuibles; se usan en local sin subirlos al repositorio ([arXiv](https://info.arxiv.org/help/license/reuse.html)).
- **Métricas nuevas por formato:**
  - **Cobertura:** porcentaje de nodos modelados frente a `Preserved*`. Es la cifra que dice qué falta editar, igual que el informe de cobertura de rstex2word.
  - **Validez del fragmento regenerado** (M2).
  - **Tiempo de apertura y memoria por MB**, para que la ligereza también se mida.
- **Comparación visual, solo en desarrollo:** convertir el corpus a PDF con LibreOffice sin interfaz y comparar el número de páginas y la posición de los saltos con la maquetación de TeXSync. Es una herramienta de `tools/`, nunca una dependencia de la app.

## 4. Rendimiento medido

Medido en este equipo con .NET 10 (JIT, Release), sobre 20.000 fragmentos `w:rPr` de 4 hijos. Los números son de la segunda vuelta, ya en caliente.

| Operación | Total | Por fragmento |
| --- | --- | --- |
| `XElement.Parse` + insertar hijo + serializar | 437 ms | ~22 µs |
| Clase tipada del SDK + `AddChild` + `OuterXml` | 1.070 ms | ~54 µs |
| Clase tipada del SDK + `Validate(elemento)` | 1.009 ms | ~50 µs |
| Primera vuelta de la versión tipada (incluye JIT) | 3.492 ms | — |

Conclusiones:

- Editar un párrafo cuesta microsegundos con cualquier vía: lo que importa es **no** pasar por el SDK en los fragmentos copiados byte a byte.
- Por eso M1 usa el SDK solo para **calcular** el orden, con una caché por (padre, hijo, hijo): tras la primera consulta cuesta una búsqueda en diccionario. El escritor sigue con `XElement`.
- La validación de M2 añade unos 50 µs por fragmento regenerado. Guardar 1.000 párrafos editados suma unos 50 ms. Aceptable; si no lo fuera, se puede validar solo en compilaciones de desarrollo.
- El coste de la primera vuelta es JIT. Con Native AOT no existe, pero el código de las clases tipadas entra en el ejecutable (siguiente tabla).
- `AddChild` rechaza los elementos que el SDK no conoce. M1 los deja donde estaban en lugar de moverlos.

### Tamaño con Native AOT

Ejecutable de consola publicado con `PublishAot` para win-x64 (Release, `InvariantGlobalization`). Cada variante usa lo indicado sobre una cadena XML:

| Variante | Qué usa | Tamaño | Diferencia |
| --- | --- | --- | --- |
| Base | Solo `XmlReader` | 5,4 MB | — |
| Un fragmento | `w:pPr` tipado + `AddChild` | 7,5 MB | +2,0 MB |
| Word como hoy | `pPr`, `tblPr`, `styles` + `Validate(elemento)` | 8,9 MB | +3,5 MB |
| **Fragmentos de los tres formatos** | Además de Word: `CellFormat`, `Font` (Excel), `ShapeProperties`, `BodyProperties`, `ListStyle`, `ColorScheme` (PowerPoint/DrawingML) | **9,1 MB** | **+3,7 MB** |
| Partes raíz enteras | `Worksheet`, `Stylesheet`, `SlideLayout`, `Theme` + `Validate(Worksheet)` | 23,3 MB | +17,9 MB |
| DOM completo | Recorrer `Descendants()` de `Document`, `Worksheet` y `Slide` | 22,8 MB | +17,4 MB |

Conclusión: **interpretar fragmentos con clases tipadas es barato**. Añadir Excel y PowerPoint encima de lo que ya usa Word cuesta unos 0,2 MB. Interpretar **partes raíz enteras** o recorrer el DOM arrastra casi todo el esquema, unos 17 MB más. De aquí salen tres reglas:

- En tiempo de ejecución, solo fragmentos: nunca `new Worksheet(xml)`, `new SlideLayout(xml)` ni `Descendants()` sobre una parte completa. De una maqueta o un tema se aíslan con `XmlReader` los fragmentos que importan (`p:sp` del marcador, `a:clrScheme`, `p:txStyles`) y solo esos se interpretan.
- El oráculo de orden (M1) solo construye padres y hijos vacíos, así que no rompe esa regla.
- La validación de M2 sobre fragmentos pequeños no infló el binario en esta prueba. Aun así, se mide en la app real antes de activarla en la versión publicada; si pesara, se deja solo en compilaciones de desarrollo y en las pruebas.

## 5. LaTeX: lector general con rangos

Ninguna biblioteca .NET analiza LaTeX de texto completo ni está mantenida. Las referencias que mejor encajan con la fidelidad byte a byte son:

| Proyecto | Lenguaje y licencia | Qué tomar |
| --- | --- | --- |
| **texlab** / **badness** | Rust (texlab, GPL-3.0; no copiar código) | Árbol sintáctico **sin pérdidas** (rowan): se analiza la *superficie* de TeX (comandos, grupos, entornos, comentarios, espacios) sin expandir macros ni resolver categorías. Es el diseño a copiar. |
| **unified-latex** | TypeScript, MIT | AST con posiciones y una lista amplia de firmas de comandos y entornos (cuántos argumentos toma cada uno). |
| **rstex2word** ([GitHub](https://github.com/yfyang86/rstex2word)) | Rust, MIT, sin dependencias externas | Referencia directa de **cobertura** LaTeX ↔ Word. Cubre tablas (`tabular`, `longtable`, `booktabs` con celdas combinadas), referencias cruzadas como campos vivos de Word, citas BibTeX, `\newcommand`/`\def`/`\newenvironment`, `.sty` locales, ecuaciones a OMML y un informe de cobertura. Lo que no entiende «se degrada y se anota» en vez de abortar. Al ser MIT, se pueden portar ideas y casos de prueba con atribución. No sirve como dependencia: es Rust sin enlace .NET y regenera el `.docx` sin conservar bytes. Es joven (versión 2.4.0, 43 commits, 2 estrellas). |
| **pandoc** | Haskell, GPL | Comportamiento de referencia: pasa lo desconocido como `RawBlock`/`RawInline` crudo, igual que nuestro `Preserved*`. No es sin pérdidas. |
| **LaTeXML** | Perl | Ejecuta un motor TeX. Demasiado pesado y descartado. |

Diseño propuesto para `Formats.Latex` (sin dependencias, AOT):

1. **Tokenizador de superficie sin pérdidas.** Cada token y cada nodo guarda su rango en el texto; no se expande nada. Lo no entendido es un nodo opaco que se copia tal cual, igual que el `XmlReader` con rangos de Word.
2. **Tabla de firmas como dato.** Cuántos argumentos obligatorios y opcionales tiene `\section`, `\includegraphics`, `\multicolumn`… Al estilo de unified-latex: añadir un paquete es añadir filas, no código.
3. **Interpretación por mapeo**, también como dato: `\section` → `Heading1`, `itemize` → lista, `tabular` → `Table`, entornos de ecuación → `Equation` con su LaTeX literal.
4. **Macros del autor.** `\newcommand` y `\def` sin parámetros complicados se **expanden solo para interpretar** (para saber que `\R` es `\mathbb{R}`), nunca para escribir: el `.tex` conserva la macro. Esa es la diferencia con rstex2word, que expande para convertir.
5. **Informe de cobertura** por documento, como rstex2word, dentro de `tools/TeXSync.Fidelity`.

El analizador de LaTeX matemático de `LatexToOmml.cs` y la lista de comandos de rstex2word sirven para medir qué falta. Comparar nuestra cobertura OMML ↔ LaTeX con sus casos de prueba es una tarea concreta y barata.

## 6. Excel: fórmulas sin motor pesado

- Mostrar el valor en caché (`<v>`) y escribir `fullCalcOnLoad` si se edita algo de lo que dependen fórmulas (ADR-0025).
- Si más adelante se quiere calcular en la app, la opción ligera es **ClosedXML.Parser** (MIT, pocas asignaciones, solo analiza y da un AST), más un evaluador propio de las ~50 funciones más comunes. Lo demás muestra el valor en caché.
- Se descartan como motor el CalcEngine de ClosedXML (atado a su modelo y su DOM) y XLParser (MPL-2.0, más pesado; su autor lo va a sustituir por ClosedXML.Parser).

## 7. Orden de trabajo revisado

El paso nuevo **0** da beneficio inmediato en Word, no cambia fronteras y prepara Excel y PowerPoint:

0. **Infraestructura general en `Formats.Docx`** (sin cambio de comportamiento medible en el banco):
   1. `SchemaOrder` (M1), que sustituye las tablas de `WordNames`, las listas de `settings.xml` y `StyleOrder`. ✅ Hecho: `SchemaOrder.Set<T>` y `Ranks<T>` usan `AddChild` del SDK con caché; banco 121 de 121 sin pérdidas.
   2. Validación de fragmentos regenerados (M2) y reescritura de `DocxRepair` sobre fragmentos tipados en lugar de regex.
   3. Lector común de `mc:AlternateContent` (M3).
1. **Sustitución de fuentes** (M6) y lectura de fuentes incrustadas en `Rendering`.
2. **Ampliar el banco** (M7): cobertura por documento, tiempo y memoria, y corpus de POI para `.xlsx` y `.pptx` (solo validar).
3. **Exportar a LaTeX** desde el modelo. ✅ Hecho en `TeXSync.Formats.Latex`. `TeXSync.Fidelity latex corpus/ --compile lualatex` exporta y compila el corpus: 120 de 121 documentos compilan; al otro le falta `wrapfig.sty` en el TinyTeX de la prueba (el paquete que pone el texto alrededor de una imagen).
4. **Leer LaTeX** con el tokenizador de superficie y las tablas de firmas. ✅ Hecho en `TeXSync.Formats.Latex` (`LatexFile.Load`). Al guardar se copia el original y solo cambia lo editado.
   - **Banco:** `TeXSync.Fidelity latex-read <carpeta> --compile lualatex` rearma cada archivo, corrige, borra, parte y pone en negrita una muestra de párrafos repartidos por el documento, y vuelve a leer el resultado. Con los 121 `.tex` exportados del corpus y 3 muestras escritas a mano (`tests/latex/`), 124 de 124 se rearman idénticos y pasan todas las ediciones. Compilan 122 copias editadas. Las otras dos no compilan tampoco sin editar: a una le falta `multirow.sty` en el TinyTeX de la prueba y la otra es un trozo sin preámbulo.
   - **Robustez:** los 907 `.tex` de TinyTeX, que son casi todos código de paquetes y no documentos, se abren sin caídas y se rearman idénticos. Algunas ediciones sí fallan en ellos, porque redefinen la sintaxis de TeX sobre la marcha.
   - **En la app:** Abrir y Guardar como admiten `.docx` y `.tex`. Guardar en el otro formato convierte una copia a través del modelo (`Document.Receive`) y la abre en otra ventana.
   - **Índice, referencias, citas, notas, vínculos y números de ecuación:** ✅ se ven como en el PDF, se actualizan al editar y pasan en los dos sentidos como campos y notas de Word o como órdenes de LaTeX ([ADR-0027](adr/ADR-0027-referencias-y-notas.md)).
   - **Artículos reales:** ✅ medido con 10 artículos de arXiv descargados solo en local (no están en el repositorio): ResNet, BERT, «Attention Is All You Need», LoRA, ATLAS y otros, de 1995 a 2021. Los 10 se rearman idénticos, sus 5.611 fórmulas se dibujan y sobreviven a Word (antes fallaban 328 y unas 100), y los 10 compilan con pdflatex tras pasar por Word y volver. Los fallos se corrigieron por causa y no por artículo: archivos con `\input`, macros de `.sty` propios, órdenes antiguas (`\rm`, `\over`), portadas de revista y bibliografías `.bbl`.
   - **Segunda tanda de arXiv:** ✅ otros 10 artículos (VAE, GAN, Adam, Bahdanau, GPT-3, Perelman, Maldacena en TeX plano y repeticiones de la primera) se rearman idénticos. Al editarlos salió que una cita cuya entrada se borra de la bibliografía se leía con su clave y no «??» como en LaTeX; ya se corrigió. Quedan dos límites conocidos: las letras de subfiguras y los rótulos de un entorno (Prueba, Teorema 4.1) no se renumeran ni se mueven al borrar el primer párrafo hasta volver a abrir, y el TeX plano de harvmac solo se conserva.
   - **Imágenes que se mueven:** ✅ una imagen con el texto alrededor es un `wrapfigure`; si está en una figura, pasa a un lado la figura entera con su leyenda. Al cambiarla de sitio se van con ella la leyenda, la etiqueta y el centrado, y se renumeran las referencias. El recorte es `trim` y `clip`. Al guardar en otra carpeta van también las clases, paquetes, bibliografías y figuras que el archivo necesita.
   - **Aspecto en Word:** ✅ un `.tex` guardado como `.docx` lleva los estilos del documento de LaTeX (fuente, tamaños, sangrías y espacios) y no los de un documento nuevo de Word. El artículo de prueba ocupa 18 páginas en TeXSync y en Word; antes, 24.
   - **Figuras en PDF:** ✅ se dibujan con PDFium y pasan a Word como PNG ([ADR-0028](adr/ADR-0028-figuras-en-pdf-con-pdfium.md)). Las 33 de los artículos de prueba se ven y tienen su tamaño.
   - **Figuras en EPS:** ✅ las dibuja un intérprete propio de PostScript, sin Ghostscript, y pasan a Word como PNG ([ADR-0032](adr/ADR-0032-eps-con-interprete-propio.md)). Se ven las 41 de los artículos de prueba (ROOT, HIGZ, JaxoDraw, Photoshop y dvips).
   - **Falta:** los márgenes que fija la clase de una revista, y lo que la ADR-0027 deja fuera.
5. En adelante, como el estudio: PowerPoint con M3, M4 y M5 ya hechos, luego Beamer y luego Excel.

## 8. Notas

- Al publicar con AOT, NuGet avisa de que `Microsoft.DotNet.ILCompiler` 10.0.13, el que resuelve el SDK 10.0.402 instalado, tiene una vulnerabilidad alta conocida ([GHSA-p3jp-9v83-76w9](https://github.com/advisories/GHSA-p3jp-9v83-76w9)). Conviene actualizar el SDK de .NET antes de publicar binarios.
- Las licencias marcadas «comprobar» y el detalle de las secciones de ECMA-376 deben confirmarse antes de incluir archivos o citarlas en una ADR.
