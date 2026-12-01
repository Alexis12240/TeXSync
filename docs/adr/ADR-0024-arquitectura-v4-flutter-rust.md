# ADR-0024: Arquitectura modular v4 (Flutter Desktop Material 3 + Núcleo Rust)

- **Estado:** Aceptado
- **Fecha:** 2026-12-01
- **Licencia:** Apache-2.0

## Contexto

La auditoría de `feat/ux-ui-v3` evidenció tres cuellos de botella estructurales:
1. Coexistencia de dos interfaces en Windows (`desktop/TeXSync.App` en WinUI 3 y `desktop/TeXSync.NativePreview` en C++/Win32 Rich Edit de `ADR-0023`), incrementando la deuda técnica y el peso del runtime.
2. Parseo/escritura manual de `.docx` y `.pptx` con `ZipArchive` + `roxmltree`, que descarta estilos, temas, patrones de diapositivas y partes XML externas en round-trip.
3. AST matemático limitado en `texsync-ir/src/math.rs` (5 variantes), insuficiente para paridad bidireccional `LaTeX <-> OMML`.

## Decisión

1. **Interfaz nativa ligera en Flutter Desktop (`ui/`):** Compilación AOT a código máquina nativo, Material Design 3 oficial (`useMaterial3: true`), iconos `material_symbols_icons` (Apache-2.0) y soporte multiplataforma (Windows, macOS, Linux).
2. **Puente FFI único:** `flutter_rust_bridge` conectando `ui/` con `core/crates/texsync-ffi`.
3. **Núcleo modular en Rust edition 2024 (licencias MIT / Apache-2.0):**
   - `texsync-ir`: IR canónico sin pérdidas (`RawTex`, `OoxmlBag`, `SpanAnchor`, `EmbeddedIrManifest`) + marcas `automerge` migradas desde `word_authoring.rs`.
   - `texsync-latex`: CST incremental (`tree-sitter-latex`, MIT) y escritor LaTeX/Beamer.
   - `texsync-math`: `MathAst` bidireccional `LaTeX <-> OMML` basado en `tex2word-math` (MIT).
   - `texsync-ooxml`: Round-trip sin pérdidas de `.docx` y `.pptx` con `ooxmlsdk` (reuso perezoso de partes ZIP intactas) + manifiesto `customXml/texsync-ir.json`.
   - `texsync-bib`: Gestión multifichero BibTeX/DOI y campos Zotero/Mendeley.
   - `texsync-layout`: Evolución del motor `harfrust` + `read_fonts` hacia un `DisplayList` único compartido entre lienzo GPU y exportación PDF vectorial fiel a Office, más TinyTeX para modo LaTeX.
   - `texsync-pkg` y `texsync-sync`: Instalador TinyTeX verificado y sincronización CRDT.
4. **Estrategia de ramas:** `v4/modular-core` como rama integradora limpia desde `main`, con subramas aisladas por visor (`v4/viewer-latex`, `v4/viewer-pdf`, `v4/viewer-word`, `v4/viewer-powerpoint`).

## Consecuencias

- Se descarta `TeXSync.NativePreview` (C++/Win32) y se archiva la UI WinUI 3 de `feat/ux-ui-v3` como referencia.
- Toda la lógica documental, matemática, OOXML y de maquetación queda 100 % desacoplada en Rust.
