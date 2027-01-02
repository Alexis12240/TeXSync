# Estudio: el SDK de Open XML para Word, Excel, PowerPoint y LaTeX

- **Fecha:** 2026-12-20
- **Alcance:** solo investigación y diseño, sin cambios de código. Propone la [ADR-0025](adr/ADR-0025-formatos-office-y-latex.md) (Propuesta).
- **Continuación:** [compatibilidad-general.md](compatibilidad-general.md) tiene mediciones (rendimiento y tamaño AOT), los mecanismos generales de compatibilidad y el orden de trabajo revisado.
- **Pregunta:** ¿cómo aprovechar el [Open XML SDK](https://github.com/dotnet/Open-XML-SDK) (paquete `DocumentFormat.OpenXml`) para que TeXSync abra y guarde `.docx`, `.xlsx` y `.pptx`, y traduzca su contenido a LaTeX y de vuelta sin añadir complejidad?

## 1. Resumen

El SDK no es un editor de documentos, sino un mapa tipado del esquema OOXML: clases para cada elemento de WordprocessingML, SpreadsheetML, PresentationML y DrawingML, un empaquetador, lectores en streaming y un validador de esquema. No dibuja nada, no calcula fórmulas y no traduce entre formatos. Por eso encaja con lo que ya hace TeXSync en Word ([ADR-0020](adr/ADR-0020-traductor-docx-hibrido.md)), y esa misma receta sirve para Excel y PowerPoint:

1. Recorrer las partes grandes (`sheetN.xml`, `slideN.xml`) con `XmlReader` y guardar rangos del texto original para copiar byte a byte lo que no cambia.
2. Interpretar con las clases tipadas del SDK solo los fragmentos ricos y pequeños: estilos, temas, propiedades de forma, tablas de DrawingML, maquetas y patrones.
3. Usar el validador del SDK en pruebas y en `tools/TeXSync.Fidelity` para comprobar que cada archivo guardado es válido.

LaTeX no necesita el SDK. Ya es la representación común de las ecuaciones (ADR-0024), y el resto (títulos, listas, tablas, imágenes) se traduce desde el modelo. La propuesta añade tres módulos de formato y uno compartido. Este último es necesario porque el código de OOXML común a Word y PowerPoint (paquete, DrawingML, OMML ↔ LaTeX) no puede vivir en `Formats.Docx` si un formato no depende de otro.

## 2. Qué ofrece el SDK hoy

| Aspecto | Situación (diciembre de 2026) |
| --- | --- |
| Versión | **3.5.1** (NuGet, marzo de 2026); es la que fija `Directory.Packages.props`. El último cambio documentado en el CHANGELOG es la 3.4.1 (2026-01-06): esquemas actualizados a la versión de Office del tercer trimestre de 2025 y menos código JIT/AOT. |
| Licencia | MIT. Lo mantiene Microsoft dentro de la fundación .NET. |
| Plataformas | `net8.0`, `net10.0`, `netstandard2.0` y .NET Framework 3.5, 4.0 y 4.6. |
| Paquetes | `DocumentFormat.OpenXml.Framework` (infraestructura: paquetes, lectores, validador; DLL de **0,48 MB**) y `DocumentFormat.OpenXml` (las clases generadas de todos los esquemas; DLL de **8,0 MB**). Además existen `DocumentFormat.OpenXml.Linq` (constantes `XName` por espacio de nombres) y `DocumentFormat.OpenXml.Features`. En `net8.0` el Framework depende de `System.IO.Packaging` 8.0.1. |
| AOT y recorte | Las dos DLL declaran metadatos de recorte y AOT. En la 3.0 se eliminó la reflexión de la API de partes para no inflar los binarios AOT, y en la 3.4.1 se redujo aún más el tamaño. TeXSync ya compila `Formats.Docx` con `IsAotCompatible` sin avisos. Con AOT solo entran en el ejecutable las clases que se usan, así que añadir Excel y PowerPoint solo suma las clases tipadas que se toquen (hay que medirlo; ver § 9). |
| SpreadsheetML | Clases para libro, hojas, celdas, cadenas compartidas, estilos (`Stylesheet`), nombres definidos, tablas, formato condicional y gráficos. **No evalúa fórmulas**: solo guarda su texto y el valor en caché. |
| PresentationML | Presentación, diapositivas, maquetas, patrones, notas, tablas y formas de DrawingML (`a:tbl`, `p:sp`, `p:pic`), temas y transiciones. **No dibuja**. |
| Lectores en streaming | `OpenXmlReader` y `OpenXmlPartReader` (SAX sobre una parte, con `GetLineInfo` y opción para ignorar espacios), y desde la 3.0 lectores tipados por paquete: `WordprocessingDocumentPartReader`, `SpreadsheetDocumentPartReader` y `PresentationDocumentPartReader`. |
| Validador | `OpenXmlValidator` con `FileFormatVersions` hasta `Microsoft365`; valida un paquete o una parte. |
| Límites conocidos | El README avisa de que en .NET Core los ZIP no se escriben en streaming y la memoria puede dispararse con el DOM. Tampoco hay renderizado, conversión a HTML o PDF ni cálculo. |

Fuentes: [repositorio](https://github.com/dotnet/Open-XML-SDK), [CHANGELOG](https://github.com/dotnet/Open-XML-SDK/blob/main/CHANGELOG.md), [NuGet](https://www.nuget.org/packages/DocumentFormat.OpenXml), [migración a la 3.0](https://learn.microsoft.com/en-us/office/open-xml/migration/migrate-v2-to-v3). Los tamaños de las DLL se midieron en la caché local de NuGet (`lib/net8.0`).

### ¿Sirven `OpenXmlReader` y `OpenXmlPartReader` en lugar de `XmlReader`?

No para el cuerpo. Emiten elementos tipados, pero no dan el **rango de caracteres** de cada elemento en el texto original, y ese rango es la base de la copia byte a byte (ADR-0019). Tampoco aportan velocidad frente a `XmlReader`, que es lo que usan por dentro. Tienen sentido en otros casos:

- Para **solo leer** contenido que no se va a reescribir, como el texto de una hoja enorme que se pega en un Word, o las notas del orador al exportar a Beamer.
- Para interpretar un fragmento suelto ya aislado. Hoy se hace construyendo el elemento tipado a partir de su XML externo (`new Table(outerXml)`), que es más sencillo.

**Recomendación:** mantener `XmlReader` con rangos en todas las partes editables y no usar el DOM (`*Document.Open(...).MainDocumentPart.Document`) en tiempo de ejecución.

## 3. Qué usamos ya y qué más nos conviene usar

### Ya en uso

| Dónde | Qué |
| --- | --- |
| `Formats.Docx` (`Drawings.cs`, `Measures.cs`, `StyleReader.cs`, `NumberingReader.cs` y la lectura de `w:tblPr`, `w:tcPr` y `w:sectPr`) | Clases tipadas sobre fragmentos sueltos, con los espacios de nombres en ámbito (`Namespaces.cs`). |
| `tools/TeXSync.Fidelity` (`FidelityCheck.cs`) | `WordprocessingDocument.Open` + `OpenXmlValidator(FileFormatVersions.Microsoft365)` para contar errores de esquema antes y después de guardar. |
| `tools/TeXSync.Fidelity` (`CorpusGenerator.cs`) | `WordprocessingDocument.Create` para generar documentos de prueba sintéticos. |
| `tests/` (`Packages.cs`, `NewDocumentTests.cs`, `DocxEditingTests.cs`) | El validador sobre lo que escribe TeXSync. |

El paquete (ZIP, relaciones y tipos de contenido) se lee con `ZipArchive` y `XmlReader` en `PackageIndex.cs`, sin `System.IO.Packaging`. Así debe seguir: el empaquetador del SDK reescribe el ZIP entero.

### Conviene añadir

| Uso | Clases del SDK | Para qué |
| --- | --- | --- |
| Estilos de Excel | `Stylesheet`, `NumberingFormats`, `CellFormats`, `Fonts`, `Fills`, `Borders` | Resolver el formato de cada celda (`s="n"`). La parte es pequeña, como `styles.xml` de Word. |
| Cadenas compartidas | `SharedStringItem` (texto enriquecido `r`/`rPr`) | Solo las entradas con formato; las de texto plano se leen con `XmlReader`. |
| Libro | `Workbook`, `Sheets`, `DefinedNames`, `CalculationProperties` | Orden y visibilidad de hojas, nombres y `fullCalcOnLoad` (§ 5.1). |
| Diapositivas | `ShapeProperties`, `Transform2D`, `BodyProperties`, `ListStyle`, `Drawing.Table`, `Picture`, `GraphicFrame` | Geometría, cuadro de texto y tablas de cada forma. |
| Herencia de PowerPoint | `SlideLayout`, `SlideMaster`, `PlaceholderShape`, `TextStyles` | Posición y estilo que una forma hereda de su maqueta y su patrón. |
| Tema (los tres formatos) | `Drawing.Theme`, `ColorScheme`, `FontScheme` | Colores y fuentes del tema. Hoy `PackageIndex` lee los colores a mano para las formas de Word; conviene un único lector compartido. |
| Validación | `SpreadsheetDocument.Open`, `PresentationDocument.Open` + `OpenXmlValidator` | Ampliar `TeXSync.Fidelity` y las pruebas a `.xlsx` y `.pptx`. |
| Corpus sintético | `SpreadsheetDocument.Create`, `PresentationDocument.Create` | Casos mínimos (celdas combinadas, fórmulas, marcadores de posición) en `CorpusGenerator`. |

**No conviene:** el DOM completo en tiempo de ejecución, `OpenXmlPackage.Save`/`Clone` para guardar (reserializa y rompe los bytes), ni `DocumentFormat.OpenXml.Linq` (solo ahorra cadenas de espacios de nombres, que ya están en `WordNames.cs`).

## 4. Fronteras: módulos propuestos

Hoy `Formats.Docx` contiene piezas que no son de Word sino de OOXML en general: el índice del paquete OPC, los espacios de nombres en ámbito, el escape XML, las unidades EMU, el tema y DrawingML (imágenes y formas `a:`) y la traducción OMML ↔ LaTeX con su tabla de símbolos. PowerPoint necesita esas mismas piezas: sus ecuaciones son OMML dentro de `mc:AlternateContent`/`a14:m` y sus formas son DrawingML. Excel necesita el paquete, el tema y DrawingML para imágenes y gráficos. La regla «un formato no depende de otro» impide que Pptx use Docx, y copiar el código rompería «una sola ruta por responsabilidad». La salida es un módulo compartido que **no es un formato**:

| Módulo | Puede depender de | Responsabilidad |
| --- | --- | --- |
| `TeXSync.Formats.OpenXml` (nuevo) | `Model`, `DocumentFormat.OpenXml` | Infraestructura OOXML común: índice del paquete y relaciones, partes nuevas, espacios de nombres en ámbito, escape, unidades, tema, DrawingML (imágenes, formas, tablas `a:tbl`), OMML ↔ LaTeX y la tabla de símbolos. No abre ni guarda archivos: no tiene `*File`. |
| `TeXSync.Formats.Docx` | `Model`, `Formats.OpenXml`, `DocumentFormat.OpenXml` | Word, como hoy, sin las piezas que pasan a `Formats.OpenXml`. |
| `TeXSync.Formats.Xlsx` (nuevo) | `Model`, `Formats.OpenXml`, `DocumentFormat.OpenXml` | Excel ↔ modelo. |
| `TeXSync.Formats.Pptx` (nuevo) | `Model`, `Formats.OpenXml`, `DocumentFormat.OpenXml` | PowerPoint ↔ modelo. |
| `TeXSync.Formats.Latex` (nuevo) | `Model` | LaTeX (`.tex`) ↔ modelo. Sin dependencias externas: las ecuaciones ya están en LaTeX en el modelo. |

Siguen valiendo las reglas: un formato no depende de otro formato (`Formats.OpenXml` no es un formato y no conoce a ninguno), las traducciones pasan por el modelo y `Rendering` no conoce formatos. `ArchitectureTests` añade una regla por módulo y otra que prohíbe a `Formats.OpenXml` referenciar cualquier `TeXSync.Formats.*`.

**Prueba de eliminación** (si al quitar una capa su complejidad se reparte entre quienes la usan, se conserva). Si se quita `Formats.OpenXml`, su código se duplica en Docx y Pptx (unas 1.700 líneas solo de OMML ↔ LaTeX y símbolos) o se rompe la regla 2. Encapsula complejidad real, así que se conserva. Se crea cuando lo necesite el segundo formato OOXML (Pptx), no antes, moviendo el código sin cambiar su comportamiento y con el banco de fidelidad igual.

Alternativa descartada: llevar OMML ↔ LaTeX al modelo. El modelo no puede conocer XML (regla 1).

## 5. Qué le falta al modelo

Hoy `Document` es un documento de flujo: bloques, página, secciones, encabezados, estilos y recursos. Una hoja de cálculo y una presentación no son flujo: una es una cuadrícula dispersa y la otra, páginas de tamaño fijo con objetos en posiciones absolutas. Meterlas en `Document.Blocks` obligaría a toda la app a distinguir casos. Se proponen **dos raíces nuevas** que reutilizan los nodos existentes (`Paragraph`, `Table`, `Image`, `Equation`, `Shape`, `Origin`, `ResourceSet`) y un tipo común mínimo para la app:

```csharp
// Raíz común: lo que la app abre, edita, guarda y pasa entre formatos.
public abstract record Content(object? Source) { public ResourceSet Resources { get; init; } }
public sealed record Document(...) : Content          // el actual, sin cambios de forma
public sealed record Presentation(SlideSize Size, ImmutableArray<Slide> Slides, object? Source = null) : Content
public sealed record Workbook(ImmutableArray<Worksheet> Sheets, object? Source = null) : Content
```

### 5.1 Hojas y celdas

```csharp
public sealed record Worksheet(string Name, ImmutableArray<Row> Rows, ImmutableArray<CellRange> Merged) : Node
{ public ImmutableArray<ColumnFormat> Columns { get; init; } public SheetVisibility Visibility { get; init; } }
public sealed record Row(int Index, ImmutableArray<Cell> Cells, Length? Height = null) : Node   // solo filas con contenido
public sealed record Cell(int Column, CellValue Value, CellStyle Style, string? Formula = null) : Node
public abstract record CellValue;   // Number(double), Text(ImmutableArray<Inline>), Bool, Error(string), Empty
public sealed record CellStyle(string? NumberFormat, RunFormat Font, ParagraphAlignment Horizontal, CellVerticalAlignment Vertical,
                               string? Fill, BorderSet Borders, bool Wrap);
```

- **Disperso por filas.** Un `Origin` por fila, con rango sobre `sheetN.xml`. Una fila sin cambios se copia byte a byte, igual que un párrafo de Word.
- **Fórmulas.** El modelo guarda el texto de la fórmula y el último valor calculado. Ni el SDK ni TeXSync calculan. Si se edita una celda de la que dependen fórmulas, al guardar se marca `calcPr fullCalcOnLoad="1"` en `workbook.xml` y Excel o LibreOffice recalculan al abrir. Mientras tanto se muestra el valor en caché, marcado como desactualizado. Calcular en la app sería una fase aparte y opcional (§ 7).
- **Cadenas compartidas.** Al guardar nunca se renumeran: las cadenas nuevas se añaden al final de `sharedStrings.xml`, así las filas sin editar siguen siendo idénticas.
- **Hojas grandes.** Las celdas se leen en streaming. Si hiciera falta, las filas fuera de la vista pueden quedar como rangos sin materializar (AGENTS.md § 2), pero no en la primera versión.
- **No editable al principio** (`PreservedBlock` a nivel de hoja o de parte, conservado byte a byte): gráficos, tablas dinámicas, formato condicional, validación de datos, segmentaciones y macros (`.xlsm` se abre en solo lectura o se guarda con la parte VBA intacta).

### 5.2 Diapositivas

```csharp
public sealed record Slide(ImmutableArray<SlideObject> Objects, string? LayoutName, bool Hidden) : Node
{ public ImmutableArray<Block> Notes { get; init; } public SlideBackground? Background { get; init; } }
public sealed record SlideObject(Frame Frame, SlideObjectKind Kind, PlaceholderRole? Placeholder) : Node   // Title, Body, Subtitle...
// Kind: TextBox(Shape con Blocks) | Picture(Image) | TableObject(Table) | Group(SlideObjects) | Preserved
public readonly record struct Frame(Length X, Length Y, Length Width, Length Height, double RotationDegrees = 0);
```

- **El texto de una forma es el mismo `Paragraph` de Word.** DrawingML (`a:p`/`a:r`/`a:rPr`) se traduce a los mismos `Paragraph`, `TextRun` y `Equation`, así que el editor, la búsqueda y el renderizado de párrafos se reutilizan.
- **Herencia maqueta → patrón.** Un marcador de posición sin `a:xfrm` toma su posición de la maqueta y, si no, del patrón. El lector resuelve esa cascada y el modelo recibe valores resueltos, como pasa hoy con los estilos de Word. Al guardar solo se escribe lo que cambió.
- **El rol del marcador** (`Placeholder`) es lo que permite exportar a Beamer: el título va a `\frametitle` y el cuerpo, al contenido del marco.
- **No editable al principio:** animaciones, transiciones, SmartArt, gráficos, vídeo y audio. Se conservan byte a byte.

### 5.3 Lo que no cambia

`Origin`, `PreservedBlock`/`PreservedInline`, `Wrapper`, `ResourceSet` y `Equation(Latex, Display)` sirven tal cual en los tres formatos. `Rendering` necesitará una vista de diapositiva (posiciones absolutas, reutilizando la maquetación de párrafos dentro de cada cuadro) y una vista de cuadrícula para hojas. Las dos dibujan desde el modelo, sin conocer formatos.

## 6. Traducción a LaTeX y desde LaTeX

### 6.1 Principio

`Formats.Latex` traduce **modelo ↔ `.tex`**, nunca Word ↔ LaTeX directamente. Gracias a eso, cualquier formato que llegue al modelo se exporta a LaTeX sin código adicional. Si el usuario abre un `.docx` y elige «Guardar como LaTeX», la app hace `DocxFile.Open` → `Document` → `LatexFile.Write`.

### 6.2 Exportación (modelo → LaTeX)

| Modelo | LaTeX | Nota |
| --- | --- | --- |
| `Paragraph` con estilo `Heading1`…`Heading4`, `Title` | `\section`, `\subsection`, `\subsubsection`, `\paragraph`, `\title` + `\maketitle` | Por identificador del estilo integrado. Un estilo propio se exporta como `\newcommand` generado o como texto normal. |
| `TextRun` negrita, cursiva, subrayado, fuente, tamaño, color | `\textbf`, `\emph`/`\textit`, `\underline`, `\fontspec`/`{\fontsize}`, `\textcolor` (`xcolor`) | Se escapan `# $ % & _ { } ~ ^ \`. |
| Listas (`Lists.cs`) | `itemize`/`enumerate` anidados; `enumitem` para el formato del número | |
| `Table` | `tabular` (o `longtable` si ocupa más de una página); `\multicolumn` y `\multirow` para celdas combinadas; anchos de `Grid` en columnas `p{…}`; bordes con `\hline`/`\cline` o `booktabs` | Celdas sombreadas con `\cellcolor` (`colortbl`). |
| `Image` | `\includegraphics[width=…]{figN.png}` dentro de `figure` si flota. La imagen sale de `ResourceSet` a una carpeta junto al `.tex`. | EMF y WMF no los admite pdfLaTeX: se avisa o se convierte (§ 7). |
| `Equation` | `$…$` o `\[…\]` **tal cual**: el modelo ya guarda LaTeX (ADR-0024). | No hace falta traducir OMML: eso ya lo hizo `Formats.Docx` al leer. |
| `PageSetup` y secciones | `geometry` (papel, márgenes, orientación); `\newpage`/`\clearpage` en saltos | |
| Encabezados y pies | `fancyhdr`; el campo de número de página, `\thepage` | |
| Hipervínculos (`Wrapper`) | `\href` (`hyperref`) | |
| `PreservedBlock`/`PreservedInline` | Comentario `% TeXSync: …` con el texto plano | Lo no modelado no tiene equivalente LaTeX y se advierte en un informe al exportar. |
| `Presentation` | Clase `beamer`: un `frame` por diapositiva; título del marcador al `\frametitle`; objetos con `\begin{textblock*}` (`textpos`) si se quiere conservar la posición, o en orden de lectura si se prefiere LaTeX limpio | Dos modos: «fiel» y «limpio». |
| `Workbook` (rango o hoja) | `tabular` con los valores mostrados (con su formato numérico aplicado); `siunitx` para alinear números | Una hoja entera rara vez cabe en una página: se exporta un rango o una hoja por tabla. |

El preámbulo se genera con solo los paquetes que se usan, en orden estable, para que el `.tex` sea legible y el diff entre exportaciones sea pequeño.

### 6.3 Importación (LaTeX → modelo)

LaTeX es un lenguaje de macros Turing completo, así que **no se puede interpretar todo**. La estrategia es la misma que con Word: entender un subconjunto y conservar el resto.

1. **Lector propio con rangos.** Un analizador léxico de TeX (categorías de caracteres, comandos, grupos, entornos y comentarios) que recorre el `.tex` en una pasada y registra, para cada nodo, su rango de caracteres en el texto original. Así se aplica la misma fidelidad que en Word: un párrafo o entorno sin cambios se escribe **byte a byte**, con su formato, comentarios y macros del autor.
2. **Subconjunto entendido.** Lo que el exportador escribe (tabla de § 6.2) más lo habitual en artículos: `\section*`, `\label`/`\ref` (como `Wrapper`), `\cite` (conservado), `figure`, `table`, `tabular`, `itemize`/`enumerate`/`description`, `equation`/`align` (pasan a `Equation` con su LaTeX literal) y `\input`/`\include` (se siguen al leer el proyecto).
3. **Lo demás se conserva.** Un comando o entorno desconocido pasa a `PreservedInline` o `PreservedBlock` con su texto LaTeX exacto. Se ve en la página como bloque de código y se guarda sin tocar. Las macros que define el autor (`\newcommand`) no se expanden: se conservan, y si una se usa dentro de una ecuación, se pasan a RaTeX las definiciones del preámbulo (KaTeX admite `\newcommand`; falta comprobar que RaTeX también).
4. **El preámbulo es una instantánea opaca** en `Document.Source`. Si una edición necesita un paquete nuevo (se insertó una tabla con celdas combinadas y falta `multirow`), el escritor añade solo ese `\usepackage`.

Ya hay piezas reutilizables: `LatexToOmml.cs` contiene un analizador de LaTeX matemático (comandos, grupos, `\left`/`\right` y entornos de matriz). Su tokenizador puede servir de base para el lector de `.tex`, pero el código no puede compartirse directamente (`Formats.Latex` no depende de `Formats.OpenXml`). Si en la práctica aparece un núcleo común (tokenizar LaTeX), la opción coherente con AGENTS.md es un pequeño módulo `TeXSync.Latex.Syntax` sin dependencias que usen ambos. Se decide cuando exista ese segundo llamante.

### 6.4 Ida y vuelta

| Camino | Qué se conserva |
| --- | --- |
| `.docx` → modelo → `.docx` | Todo, byte a byte lo no editado (como hoy). |
| `.tex` → modelo → `.tex` | Todo, byte a byte lo no editado (mismo mecanismo). |
| `.docx` → modelo → `.tex` | Contenido y estructura del subconjunto; lo no modelado, como comentario con aviso. |
| `.tex` → modelo → `.docx` | El subconjunto entendido. Los bloques conservados de LaTeX van a Word como texto de código, y las ecuaciones, como OMML real gracias a `LatexToOmml`. |
| `.docx` → `.tex` → `.docx` | Estructura sí, bytes no. Es una conversión, no una edición. |

La edición simultánea de un mismo documento en Word y en LaTeX (dos vistas sobre un modelo) queda para después: exige elegir qué instantánea manda al guardar, y merece su propia ADR.

## 7. Alternativas libres y nativas en .NET

Todas son C# puro, sin servicios ni WebView. Ninguna sustituye la estrategia de fragmentos con rangos, pero algunas sirven para piezas concretas.

| Biblioteca | Licencia | Qué hace | Veredicto para TeXSync |
| --- | --- | --- | --- |
| **ClosedXML** | MIT | Excel de alto nivel sobre el DOM del SDK, con motor de fórmulas propio. | No como lector: carga todo el libro y reescribe el paquete. Su motor de cálculo es lo más interesante si algún día se calcula en la app, pero arrastra el DOM. Mejor un evaluador propio sobre el modelo. |
| **MiniExcel** | Apache-2.0 | Lectura y escritura de `.xlsx` en streaming y con poca memoria. | Buena referencia de rendimiento. No conserva bytes ni estilos al reescribir: no sirve como formato. |
| **Sylvan.Data.Excel**, **ExcelDataReader** | MIT | Lectores muy rápidos de solo lectura (`.xlsx`, `.xls`). | Útiles para importar `.xls` antiguo a un `Workbook` nuevo (sin fidelidad). |
| **NPOI** | Apache-2.0 | Port de Apache POI: `.xls`, `.doc` y `.ppt` binarios y OOXML. | Única vía libre para los binarios antiguos (`.doc`, `.xls`, `.ppt`) si hiciera falta importarlos. Es pesada y se usaría solo para convertir al abrir. |
| **ShapeCrawler** | MIT | PowerPoint de alto nivel sobre el SDK. | Buen ejemplo de cómo resolver la herencia de marcadores de posición. Usa el DOM, así que no se adopta. |
| **Open-XML-PowerTools** (Microsoft, archivado) y su derivado **Clippit** | MIT | `DocumentBuilder`, `HtmlConverter`, `FormattingAssembler` y comparación de documentos. | Archivados o poco activos y con DOM. Sirven como referencia de algoritmos (resolución de formato, comparación), no como dependencia. |
| **XLParser** | MPL-2.0 | Gramática de fórmulas de Excel (Irony). | Si se calcula en la app, permite analizar fórmulas para el grafo de dependencias. La licencia es compatible si se usa sin modificar. |
| **PdfPig** | Apache-2.0 | Lectura de PDF (texto, posiciones, imágenes). | Para el PDF de la visión del proyecto (importar), fuera de este estudio. |
| **PDFsharp** | MIT | Escritura de PDF. | Exportar a PDF desde `Rendering` (paridad: «Exportar a PDF»), fuera de este estudio. |
| **LaTeX** | — | No existe en .NET un analizador de LaTeX de texto completo y mantenido. | Lector propio con rangos (§ 6.3); RaTeX sigue siendo solo para dibujar fórmulas. |

Para **compilar** un `.tex` a PDF dentro de la app (no hace falta para traducir), la opción libre y autocontenida es **Tectonic** (MIT, un solo binario en Rust que descarga paquetes de TeX Live bajo demanda). Se ejecuta como proceso externo, al estilo del TinyTeX de la ADR-0016 histórica. Se decide aparte.

## 8. Riesgos

| Riesgo | Mitigación |
| --- | --- |
| **Herencia de PowerPoint** (patrón → maqueta → diapositiva → forma, con `lstStyle` en cada nivel) muy costosa de resolver bien. | Empezar por solo lectura y comparar con capturas de PowerPoint o LibreOffice del corpus. Interpretar con clases tipadas, sin escribir un resolvedor del esquema a mano. |
| **Ecuaciones en PowerPoint**: van en `mc:AlternateContent` con una imagen de reserva (`mc:Fallback`). Si se edita la ecuación, la imagen queda obsoleta. | Al editar, escribir solo `mc:Choice` con `a14:m` y una reserva de texto. Validar con el SDK y abrir en PowerPoint antes de activarlo. |
| **Fórmulas de Excel sin calcular**: valores mostrados desactualizados tras editar. | `fullCalcOnLoad` y valor marcado como desactualizado. Calcular en la app es una fase aparte y opcional. |
| **LaTeX arbitrario** imposible de modelar entero. | Subconjunto + conservación byte a byte. Medir con un corpus de `.tex` reales (arXiv con licencia libre) el porcentaje de bloques entendidos, como el banco de Word. |
| **Tamaño del ejecutable AOT** con más clases tipadas del SDK. | Medir la diferencia de tamaño del ejecutable AOT antes y después de cada formato. Interpretar solo fragmentos y no recorrer el DOM, para que el recorte descarte el resto. |
| **El modelo se infla** al añadir hojas y diapositivas. | Raíces separadas (`Workbook`, `Presentation`) que reutilizan nodos. Nada de campos «para Excel» dentro de `Document`. |
| **Mover código de `Formats.Docx`** a `Formats.OpenXml` podría cambiar el comportamiento. | Mover sin cambios, en un solo PR, con el banco en 116/116 sin pérdidas y las pruebas en verde. Hacerlo solo cuando llegue Pptx. |
| **Hojas muy grandes** (cientos de miles de filas). | Leer en streaming y, más adelante, filas sin materializar. Medir con los `.xlsx` del juego de pruebas de Apache POI (hoy `corpus/` solo trae sus `.docx`: hay que añadirlos). |
| **Dependencia del SDK**. | Es de Microsoft, MIT y activa. El riesgo es bajo, y además solo se usa para fragmentos. |

## 9. Orden de trabajo propuesto

Cada paso termina con `dotnet build -c Release`, `dotnet test` y el banco de fidelidad sin bajar.

1. **Exportar a LaTeX** (`Formats.Latex`, solo escritura): `Document` → `.tex` + carpeta de imágenes, según la tabla de § 6.2. No cambia el modelo ni otros módulos y da valor inmediato: todo `.docx` que abre TeXSync sale a LaTeX con ecuaciones exactas. Se prueba con ida `.docx` → `.tex` sobre el corpus, comprobando que el `.tex` compila (en CI, si hay motor).
2. **Leer LaTeX** (`Formats.Latex`, lectura con rangos): subconjunto de § 6.3, conservación byte a byte de lo demás y ampliación de `tools/TeXSync.Fidelity` a `.tex` (sin pérdidas al guardar sin cambios).
3. **Validar y medir Excel y PowerPoint antes de escribirlos:** añadir a `corpus/` los `.xlsx` y `.pptx` del juego de pruebas de Apache POI (hoy solo están sus `.docx`) y ampliar `TeXSync.Fidelity` para abrirlos y validarlos con el SDK. Se obtiene la línea base y se mide el tamaño AOT.
4. **Modelo de presentación + `Formats.OpenXml` + `Formats.Pptx` en solo lectura:** ADR-0025 aceptada, raíz `Presentation`, extracción a `Formats.OpenXml` sin cambiar el comportamiento, lector de diapositivas y vista de diapositiva en `Rendering`.
5. **Editar PowerPoint:** texto en formas y tablas, mover y redimensionar, diapositiva nueva desde una maqueta y guardado mínimo (como la ADR-0020).
6. **Beamer:** exportar `Presentation` → `.tex` (modos «limpio» y «fiel»).
7. **Modelo de libro + `Formats.Xlsx` en solo lectura**, con vista de cuadrícula en `Rendering`.
8. **Editar Excel:** valores, texto y estilo de celda, filas y columnas, `fullCalcOnLoad`. Copiar un rango a una tabla de Word o de LaTeX (pasando por el modelo).
9. **Opcional:** calcular fórmulas en la app, importar `.xls`/`.doc`/`.ppt` binarios (NPOI) y compilar el `.tex` a PDF (Tectonic).

Los pasos 1 y 2 no tocan fronteras y pueden empezar ya. Del 4 en adelante dependen de aceptar la [ADR-0025](adr/ADR-0025-formatos-office-y-latex.md).
