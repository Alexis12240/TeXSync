# Avisos de Terceros y Licencias (`THIRD_PARTY_NOTICES`)

**TeXSync** se distribuye bajo la licencia **Apache License 2.0** (ver [`LICENSE`](LICENSE)). El proyecto integra, empaqueta o enlaza componentes de terceros bajo sus respectivas licencias:

## Componentes empaquetados o distribuidos

| Componente | Uso en TeXSync | Licencia | Ubicación / Referencia |
| :--- | :--- | :--- | :--- |
| **TikZ-cd 1.0** | Paquete LaTeX para diagramas conmutativos embebido en `texsync-pkg` | LPPL 1.3 | `core/crates/texsync-pkg/vendor/tikz-cd-1.0.zip` (`ADR-0013`) |
| **TinyTeX-1** *(descarga bajo demanda)* | Distribución ligera de TeX Live administrada en `%LOCALAPPDATA%` | Varias licencias open-source (GPL/LPPL/MIT según paquete TeX Live) | `core/crates/texsync-pkg/src/engine.rs` (`ADR-0016`) |
| **Familias tipográficas descargables** *(verificar catálogo)* | Fuentes descargadas bajo demanda desde `texsync-pkg/src/fonts.rs` | SIL Open Font License (OFL) 1.1 / Apache-2.0 *(verificar licencia exacta de cada una de las 4 familias declaradas en `fonts.rs`)* | `core/crates/texsync-pkg/src/fonts.rs` |

## Dependencias principales de Rust (`core/`)

Las licencias de todo el árbol de crates se auditan automáticamente mediante [`core/deny.toml`](core/deny.toml) (`cargo-deny check`), incluyendo entre otras:

- **Automerge** (`automerge`) — MIT
- **FlatBuffers** (`flatbuffers`) — Apache-2.0
- **HarfRust / read-fonts / unicode-segmentation** — Apache-2.0 / MIT
- **Krilla / image / roxmltree / zip / serde / sha2 / tempfile** — Apache-2.0 / MIT
- **zlib-rs** — Zlib (excepción explícita documentada en `core/deny.toml`)

## Dependencias principales de escritorio (`desktop/`)

- **Windows App SDK (`Microsoft.WindowsAppSDK`)** — MIT / Microsoft Software License Terms
- **Win2D (`Microsoft.Graphics.Win2D`)** — MIT
- **FlatSharp** — Apache-2.0
- **DocumentFormat.OpenXml** — MIT
- **xUnit / NetArchTest.Rules** — Apache-2.0 / MIT
