# AGENTS.md — Reglas de arquitectura de TeXSync

Normas para personas y agentes de IA que trabajen en este repositorio.

## 1. Visión

TeXSync es un editor nativo, libre y autoalojado: LaTeX, Word (`.docx`), PowerPoint (`.pptx`) y PDF sobre un mismo documento, en ambos sentidos. Stack: **C# .NET 10** e interfaz **Avalonia** (Skia). Sin HTML, sin WebView y sin servicios de pago. [ADR-0019](docs/adr/ADR-0019-stack-dotnet-avalonia.md)

## 2. Módulos y dependencias permitidas

| Módulo | Puede depender de | Responsabilidad |
| --- | --- | --- |
| `TeXSync.Model` | nada (solo la BCL) | Modelo documental inmutable: la única fuente de verdad. |
| `TeXSync.Formats.*` | `Model` | Traducir un formato de archivo al modelo y de vuelta. |
| `TeXSync.Formats.OpenXml` | `Model`, `DocumentFormat.OpenXml` | Lo común a los formatos de Office: paquete y relaciones, unidades, DrawingML, gráficos y ecuaciones OMML ↔ LaTeX. No es un formato y no depende de ninguno. [ADR-0025](docs/adr/ADR-0025-formatos-office-y-latex.md) |
| `TeXSync.Formats.Docx` | `Model`, `Formats.OpenXml`, `DocumentFormat.OpenXml` | Word. El SDK solo interpreta fragmentos sueltos, nunca el DOM del documento. [ADR-0020](docs/adr/ADR-0020-traductor-docx-hibrido.md) |
| `TeXSync.Formats.Pdf` | `Model`, `Pdfium` | Abrir un PDF como documento editable: deduce párrafos, títulos, listas, tablas y figuras. Solo lee; exportar es de `Rendering`. [ADR-0034](docs/adr/ADR-0034-abrir-pdf.md) |
| `TeXSync.Formats.Pptx` | `Model`, `Formats.OpenXml`, `DocumentFormat.OpenXml` | PowerPoint: abrir, editar y guardar `.pptx` sin cambiar lo no editado, y crear presentaciones. Misma estrategia que Word. [ADR-0025](docs/adr/ADR-0025-formatos-office-y-latex.md) |
| `TeXSync.Formats.Bibliography` | `Model` | Fuentes bibliográficas: RIS (Zotero, Mendeley, EndNote, Scopus) y CSL-JSON (Crossref, por DOI) como obras del modelo. BibTeX va en `Formats.Latex`. [ADR-0031](docs/adr/ADR-0031-gestor-de-referencias.md) |
| `TeXSync.Formats.Html` | `Model` | HTML del portapapeles: pegar con formato desde Word o la web y copiar hacia ellos. Analizador propio, sin DOM ni motor web. Las ecuaciones de Word las traduce quien lo llama, con `OfficeMath` de `Formats.OpenXml`; igual en `Formats.Rtf`. |
| `TeXSync.Formats.Latex` | `Model` | LaTeX (`.tex`): abrir y guardar sin cambiar lo no editado, y exportar cualquier documento del modelo. Lector propio por rangos: no ejecuta TeX, y lo que no entiende lo conserva. [Estudio](docs/estudio-open-xml-sdk.md) |
| `TeXSync.Formats.Markdown` | `Model` | Markdown de GitHub (`.md`) con fórmulas: leerlo como contenido nuevo y escribirlo con sus imágenes al lado. Analizador propio. [ADR-0053](docs/adr/ADR-0053-markdown-rtf-html-y-texto.md) |
| `TeXSync.Formats.Rtf` | `Model` | RTF del portapapeles: pegar con formato desde los programas que no dan HTML (WordPad, Outlook...) y copiar hacia ellos. Analizador propio de una pasada. |
| `TeXSync.Spelling` | nada (solo la BCL) | Ortografía: lector propio de diccionarios Hunspell (los de LibreOffice, incluidos en el ensamblado) y sugerencias. No conoce el modelo: la vista le pasa texto. |
| `TeXSync.Pdfium` | PDFium | Única entrada a PDFium: abrir un PDF, dibujar una página (también en una impresora de Windows), leer sus letras y trazos, sacar un trozo y cambiarlo tal cual (`PdfEditor`, [ADR-0037](docs/adr/ADR-0037-pdf-tal-cual.md)). Un solo cerrojo, porque PDFium no admite varios hilos. No conoce el modelo. [ADR-0034](docs/adr/ADR-0034-abrir-pdf.md) |
| `TeXSync.Rendering` | `Model`, `Pdfium`, Avalonia, RaTeX | Paginar y dibujar el documento (páginas, estilos, tablas, imágenes, ecuaciones) y exportarlo a PDF con el lienzo PDF de Skia ([ADR-0030](docs/adr/ADR-0030-exportar-a-pdf-e-imprimir.md)). RaTeX solo dibuja fórmulas ([ADR-0024](docs/adr/ADR-0024-ecuaciones-latex-y-ratex.md)) y PDFium, figuras en PDF ([ADR-0028](docs/adr/ADR-0028-figuras-en-pdf-con-pdfium.md)) y los PDF abiertos tal cual (`PdfView`, [ADR-0037](docs/adr/ADR-0037-pdf-tal-cual.md)). Las EPS las dibuja un intérprete propio de PostScript ([ADR-0032](docs/adr/ADR-0032-eps-con-interprete-propio.md)). |
| `TeXSync.Distribution` | nada (solo la BCL) | Versiones, canales firmados, descargas comprobadas y la carpeta instalada, con su integración en Windows. La usan la app, el instalador y `tools/TeXSync.Release`. [ADR-0040](docs/adr/ADR-0040-instalador-y-canales.md) |
| `TeXSync.Tex` | `Distribution` | El LaTeX del equipo: encontrarlo o descargar uno pequeño, agregarle los paquetes que falten, compilar y contar sus errores. No conoce el modelo: recibe código. [ADR-0039](docs/adr/ADR-0039-latex-pequeno.md) |
| `TeXSync.Conversion` | `Model`, `Formats.*` (menos `Bibliography`), `Rendering` | El motor de conversión: leer cualquier formato, prepararlo para otro y decir qué no pasó. Único sitio donde se decide cómo se adapta un documento a su destino. [ADR-0052](docs/adr/ADR-0052-motor-de-conversion.md) |
| `TeXSync.App` | `Model`, `Formats.*`, `Conversion`, `Rendering`, `Spelling`, `Distribution`, `Tex` | Interfaz Avalonia. Lanza LaTeX para los dibujos que TeXSync no sabe hacer (`TexDrawings`, [ADR-0038](docs/adr/ADR-0038-dibujos-de-latex.md)). |
| `TeXSync.Setup` | `Distribution`, `Tex`, Avalonia | El instalador, un solo `.exe` con la app dentro. Compila los mismos archivos de la animación de la app; no los copia. |
| `tools/*`, `tests/*` | cualquiera | Desarrollo y verificación. |

Reglas:

1. `TeXSync.Model` no conoce XML, LaTeX, OOXML, UI ni red. Los formatos guardan su instantánea original en `Document.Source`, un objeto opaco para el resto.
2. Un formato no depende de otro formato. Las traducciones entre formatos pasan siempre por el modelo.
3. El renderizado no conoce ningún formato: dibuja solo a partir del modelo.
4. La UI no guarda una copia mutable paralela del documento ni lee o escribe archivos de Office directamente.
5. `tests/TeXSync.Tests/ArchitectureTests.cs` comprueba estas fronteras. Si añades un módulo, añade su regla allí.

## 3. Fidelidad: no perder nada

- Todo nodo importado lleva un `Origin` con la huella de su contenido modelado. Si la huella no cambió, el formato escribe el fragmento original **byte a byte**.
- Lo que el modelo aún no sabe editar se representa como `PreservedBlock` o `PreservedInline`: se ve y se conserva, nunca se descarta.
- Cada avance de compatibilidad debe medirse con `tools/TeXSync.Fidelity`. Un cambio no puede bajar el número de documentos sin pérdidas ni añadir errores de esquema.

## 4. Propiedades de ingeniería

1. **Fuente única de verdad:** el estado del documento vive en `TeXSync.Model`.
2. **Una sola ruta por responsabilidad:** sin implementaciones paralelas ni capas de compatibilidad sin llamantes.
3. **Módulos profundos:** interfaz pública mínima; `internal` por defecto.
4. **Eliminar antes que acumular:** al reemplazar algo, se migran los llamantes y se borra lo viejo en el mismo cambio.
5. **Prueba de eliminación:** antes de crear una capa, pregunta si al quitarla la complejidad desaparece o se reparte entre los llamantes. Solo se conservan las que encapsulan complejidad real.
6. **Ligereza:** sin DOM completo de documentos grandes; leer en streaming y referenciar el texto original por rangos.

## 5. Verificación

Antes de cada PR, desde la raíz:

```text
dotnet build -c Release
dotnet test
dotnet run --project tools/TeXSync.Fidelity -c Release -- check corpus/
dotnet run --project tools/TeXSync.Render -c Release -- edit corpus/
```

La última es la pasada de robustez: abre, edita como en la app, guarda y reabre cada documento sin excepciones.

Si cambias el instalador, las actualizaciones o `TeXSync.Tex`, pruébalos en un Windows con `tools/probar-instalador.ps1` y con la prueba de `TexTests` que pide `TEXSYNC_PROBAR_LATEX`. No hay GitHub Actions: todo se compila y se prueba en el equipo de quien publica.

La compilación trata los avisos como errores. Las decisiones que cambian fronteras, formatos de almacenamiento o el stack se registran en `docs/adr/`.
