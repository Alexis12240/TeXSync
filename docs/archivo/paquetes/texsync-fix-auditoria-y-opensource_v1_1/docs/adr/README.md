# Registro de Decisiones de Arquitectura (ADRs) — TeXSync

Esta carpeta documenta las decisiones arquitectónicas cerradas y evolutivas de **TeXSync** usando el formato `ADR-XXXX-titulo.md`.

## Índice de ADRs

| ADR | Título | Estado | Notas de vigencia / relación |
| :--- | :--- | :--- | :--- |
| [ADR-0001](ADR-0001-contrato-binario-ffi-v1.md) | Contrato binario FFI v1 | Aceptado | Base vigente (`TSV1`, 6 símbolos `extern "C"` + FlatBuffers). |
| [ADR-0002](ADR-0002-convergencia-de-texto.md) | Convergencia del cuerpo de texto | Implementado (local) | CRDT Automerge en memoria operativo; WebRTC P2P y SQLite offline diferidos hasta cerrar visores. |
| [ADR-0003](ADR-0003-contenido-academico.md) | Figuras, ecuaciones y citas ancladas | Implementado | Extiende `ts_doc_dispatch` y códigos de error `8` y `9`. |
| [ADR-0004](ADR-0004-proyectos-y-edicion-latex.md) | Proyectos TeXSync y edición de código LaTeX | Implementado | Formato `.tsync` (límite 64 MiB) y `ApplyLatex`. |
| [ADR-0005](ADR-0005-edicion-de-diapositivas.md) | Proyección y edición de diapositivas | Implementado (texto) | Proyección base de diapositivas; objetos complejos de Office en evolución. |
| [ADR-0006](ADR-0006-figuras-en-pdf.md) | Figuras en la maquetación PDF | Implementado | Soporte PNG y JPEG en maquetación PDF. |
| [ADR-0007](ADR-0007-archivos-latex-y-anclas-del-esquema.md) | Archivos LaTeX y anclas del esquema | Parcialmente sustituido por ADR-0008 | Anclas vigentes; la decisión de Monaco/WebView2 fue reemplazada por `RichEditBox` en `ADR-0008`. |
| [ADR-0008](ADR-0008-editor-nativo-y-revision-latex.md) | Editor nativo y revisión local de LaTeX | Aceptado / Implementado | Sustituye superficie de código de `ADR-0007` (`RichEditBox`) y añade `ReviewLatex`. |
| [ADR-0009](ADR-0009-anclas-de-figuras-desde-word-y-latex.md) | Anclas de figuras desde Word y LaTeX | Aceptado / Implementado | Define `MoveFigure` por coordenadas en página; coexiste con `ReanchorFigure` (`ADR-0018`) pendiente de unificación. |
| [ADR-0010](ADR-0010-edicion-directa-y-formulas-en-vistas.md) | Edición directa y fórmulas en vistas y exportaciones | Implementado | Complementado en figuras Word y objetos PPTX por `ADR-0014` y `ADR-0018`. |
| [ADR-0011](ADR-0011-formulas-compuestas-y-edicion-en-vivo.md) | Fórmulas compuestas y edición en vivo | Implementado | Expresiones compuestas en IR, OMML y edición en vivo. |
| [ADR-0012](ADR-0012-carpetas-de-proyecto-y-vistas-enriquecidas.md) | Carpetas de proyecto y vistas enriquecidas | Implementado | Carpetas `.texsync`, `proyecto.tsync`, `documento.tex`, `figuras/`, recorte y fuentes. |
| [ADR-0013](ADR-0013-inicio-y-compilacion-de-fuentes-completas.md) | Inicio y compilación de fuentes completas | Implementado | Compilación `pdfLaTeX` e inclusión de TikZ-cd 1.0 (LPPL 1.3). |
| [ADR-0014](ADR-0014-contenido-de-office-y-tablas.md) | Contenido estructurado de Office y tablas | Implementado | Tablas en IR/LaTeX/DOCX, `EditTableCell` e imágenes en Word. |
| [ADR-0015](ADR-0015-seleccion-y-edicion-entre-vistas.md) | Selección y edición entre vistas | Implementado | `LocateSource`, SyncTeX, `ReplaceSourceLine`, `InsertSourceBlock`, `AlignFigure`. |
| [ADR-0016](ADR-0016-motor-latex-y-preparacion.md) | Preparación del motor LaTeX | Implementado (en corrección ZIP) | TinyTeX-1 v2026.11 en `%LOCALAPPDATA%` con SHA-256 vía `texsync-pkg`. |
| [ADR-0017](ADR-0017-compilacion-latex-y-recursos-vinculados.md) | Compilación LaTeX y recursos vinculados | Aceptado / Implementado | `pdfLaTeX`/`XeLaTeX`/`LuaLaTeX`, `texmf` auxiliar y vista rápida en 1 pasada. |
| [ADR-0018](ADR-0018-edicion-de-hoja-y-reubicacion.md) | Edición de hoja y reubicación de figuras | Aceptado / Implementado | `ReanchorFigure` por índice UTF-8 y exportación OOXML de figuras/tablas a `.pptx`. |
