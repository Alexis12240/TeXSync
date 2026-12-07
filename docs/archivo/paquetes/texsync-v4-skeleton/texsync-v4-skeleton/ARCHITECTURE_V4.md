# TeXSync v4 — Arquitectura Modular (Rust 2024 + UI Material Design 3 Intercambiable)

## Principios
1. **Núcleo 100 % en Rust (Apache-2.0 / MIT):** Toda la lógica de IR, CST incremental, MathAST/OMML, `.docx`/`.pptx`, layout y PDF vive en 8 crates desacoplados.
2. **Round-trip sin pérdidas:** Todo nodo no mapeado sobrevive en `RawTex` (LaTeX) o `OoxmlBag` (Word/PowerPoint) y viaja dentro del paquete OOXML en `customXml/texsync-ir.json` junto con la carga perezosa de `ooxmlsdk`.
3. **PDF 100 % fiel a Office o LaTeX:**
   - Modo Office: un único `DisplayList` alimenta tanto al lienzo GPU (WinUI 3 / Uno / Flutter) como al emisor PDF vectorial, con respaldo opcional COM (`ExportAsFixedFormat`) en Windows.
   - Modo LaTeX: compilación nativa con TinyTeX (`pdfLaTeX`/`LuaLaTeX`) + SyncTeX.

## Crates
- `texsync-ir`: Modelo canónico (`IrDocument`, `IrNode`, `RawTex`, `OoxmlBag`, `SpanAnchor`, `EmbeddedIrManifest`).
- `texsync-latex`: Parser CST incremental (`tree-sitter-latex`) y escritor LaTeX/Beamer.
- `texsync-math`: `MathAst` bidireccional (`LaTeX <-> MathAst <-> OMML`) sobre `tex2word-math`.
- `texsync-ooxml`: Codecs `.docx` y `.pptx` sin pérdidas sobre `ooxmlsdk` + validación OPC (`tex2word-validate`).
- `texsync-bib`: Gestión de citas BibTeX/DOI y campos Zotero/Mendeley.
- `texsync-layout`: Motor unificado de maquetación (páginas Word + slides 16:9) -> `DisplayList` + exportación PDF.
- `texsync-sync`: Estado colaborativo CRDT (`automerge`) y parches atómicos.
- `texsync-ffi`: Frontera estable C ABI / FlatBuffers (o `flutter_rust_bridge`) para cualquier UI Material Design 3.
