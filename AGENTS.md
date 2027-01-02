# AGENTS.md — Reglas de arquitectura de TeXSync

Normas para personas y agentes de IA que trabajen en este repositorio.

## 1. Visión y restricciones de stack

TeXSync es un editor nativo, libre y autoalojado: LaTeX, Word (`.docx`), PowerPoint (`.pptx`) y PDF sobre un mismo documento, en ambos sentidos. Stack: **C# .NET 10** e interfaz **Avalonia** (Skia). **Sin HTML, sin WebView y sin servicios de pago.** ([ADR-0019](docs/adr/ADR-0019-stack-dotnet-avalonia.md))

## 2. Fronteras de arquitectura

1. `TeXSync.Model` solo depende de la BCL (no conoce XML, LaTeX, OOXML, UI ni red). Los formatos guardan su instantánea original en `Document.Source`, un objeto opaco para el resto.
2. Un formato (`TeXSync.Formats.*`) no depende de otro formato; las traducciones pasan siempre por el modelo. `TeXSync.Formats.OpenXml` agrupa lo común a Office y no depende de ningún formato.
3. `TeXSync.Rendering` no conoce ningún formato: dibuja solo a partir del modelo.
4. `TeXSync.App` no guarda una copia mutable paralela del documento ni lee o escribe archivos de Office directamente.
5. `tests/TeXSync.Tests/ArchitectureTests.cs` comprueba estas fronteras automáticamente. Si añades un módulo, añade su regla allí.

Invariantes por módulo que no son obvios en el código:
- **`TeXSync.Pdfium`:** única entrada a PDFium, protegida con **un solo cerrojo** (PDFium no admite concurrencia).
- **`TeXSync.Formats.Docx` / `Pptx`:** el OpenXML SDK solo interpreta fragmentos sueltos, nunca el DOM completo del documento.
- **`TeXSync.Formats.Latex`:** lector propio por rangos; nunca ejecuta TeX y conserva intacto lo que no entiende.
- **`TeXSync.Formats.Html` / `Rtf`:** las ecuaciones de Word del portapapeles las traduce quien los llama, con `OfficeMath` de `Formats.OpenXml`.
- **`TeXSync.Formats.Pdf`:** solo lee y deduce un documento. Ver, seleccionar y cambiar un PDF tal cual es de `PdfView` y `PdfEditor` ([ADR-0037](docs/adr/ADR-0037-pdf-tal-cual.md)); exportar, de `Rendering`.
- **`TeXSync.Distribution` / `Tex`:** no conocen el modelo, porque el instalador los lleva dentro: `Tex` recibe código y devuelve errores ([ADR-0039](docs/adr/ADR-0039-latex-pequeno.md), [ADR-0040](docs/adr/ADR-0040-instalador-y-canales.md)).
- **`TeXSync.Setup`:** compila los mismos archivos de la animación de la app; no los copia.
- **Visibilidad y memoria:** `internal` por defecto; leer en streaming y referenciar el texto original por rangos sin cargar DOM completos de documentos grandes.

## 3. Fidelidad: no perder nada

- Todo nodo importado lleva un `Origin` con la huella de su contenido modelado. Si la huella no cambió, el formato escribe el fragmento original **byte a byte**.
- Lo que el modelo aún no sabe editar se representa como `PreservedBlock` o `PreservedInline`: se muestra y se conserva, nunca se descarta.
- Cada avance de compatibilidad debe medirse con `tools/TeXSync.Fidelity`: un cambio no puede bajar el número de documentos sin pérdidas ni añadir errores de esquema.

## 4. Verificación antes de cada PR

Desde la raíz del repositorio:

```text
dotnet build -c Release
dotnet test
dotnet run --project tools/TeXSync.Fidelity -c Release -- check corpus/
dotnet run --project tools/TeXSync.Render -c Release -- edit corpus/
```

La última es la pasada de robustez: abre, edita como en la app, guarda y reabre cada documento sin excepciones. Las decisiones que cambian fronteras, formatos de almacenamiento o el stack se registran en `docs/adr/`.

Si cambias el instalador, las actualizaciones o `TeXSync.Tex`, pruébalos en un Windows con `tools/probar-instalador.ps1` y con la prueba de `TexTests` que pide `TEXSYNC_PROBAR_LATEX`. No hay GitHub Actions: todo se compila y se prueba en el equipo de quien publica.
