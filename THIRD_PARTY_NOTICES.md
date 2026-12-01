# Avisos de terceros de TeXSync

El código original de TeXSync se publica bajo [Apache License 2.0](LICENSE). Los componentes de terceros conservan sus propias licencias.

## Paquete incluido

El [catálogo de la cinta](texsync-icon-pack/Ribbon/README.md) incluye SVG de **Material Symbols Outlined** de Google LLC, bajo Apache-2.0. TeXSync adapta el sistema de coordenadas para Win32. El manifiesto del catálogo contiene los nombres de origen y la revisión. [Licencia del proyecto de Google](https://github.com/google/material-design-icons/blob/10ecc14790612ca8fd164e3f4ffe9c16fc50d5b7/LICENSE)

TeXSync incluye el archivo [TikZ-cd 1.0](core/crates/texsync-pkg/vendor/tikz-cd-1.0.zip). Copyright 2011, 2012, 2014, 2018 y 2021 Augusto Stoffel. El archivo conserva su aviso de licencia y sus fuentes. [Ficha de CTAN](https://ctan.org/pkg/tikz-cd) · [LaTeX Project Public License 1.3 o posterior](https://www.latex-project.org/lppl/)

## Descargas bajo demanda

- **TinyTeX-1 v2026.11 para Windows.** TeXSync obtiene el autoextraíble oficial. La distribución incorpora paquetes de TeX Live bajo sus respectivas licencias. [Versión de TinyTeX](https://github.com/rstudio/tinytex-releases/releases/tag/v2026.11) · [Licencias de TeX Live](https://github.com/TeX-Live/installer/blob/master/LICENSE.TL)
- Las cinco familias del [catálogo de fuentes](core/crates/texsync-pkg/src/fonts.rs) usan la SIL Open Font License 1.1. TeXSync descarga y verifica una copia de la licencia junto con la fuente.

| Familia | Titular y texto de licencia |
| --- | --- |
| IBM Plex Mono e IBM Plex Serif | IBM Corp., 2017. El nombre `Plex` está reservado. [Mono](https://github.com/google/fonts/blob/5026800714d07231937d92eb4cceabf06e05d74e/ofl/ibmplexmono/OFL.txt) · [Serif](https://github.com/google/fonts/blob/5026800714d07231937d92eb4cceabf06e05d74e/ofl/ibmplexserif/OFL.txt) |
| Fira Code | The Fira Code Project Authors, 2014–2020. [Licencia](https://github.com/google/fonts/blob/5026800714d07231937d92eb4cceabf06e05d74e/ofl/firacode/OFL.txt) |
| Inconsolata | The Inconsolata Project Authors, 2006. [Licencia](https://github.com/google/fonts/blob/5026800714d07231937d92eb4cceabf06e05d74e/ofl/inconsolata/OFL.txt) |
| Libre Baskerville | The Libre Baskerville Project Authors, 2012. El nombre `Libre Baskerville` está reservado. [Licencia](https://github.com/google/fonts/blob/5026800714d07231937d92eb4cceabf06e05d74e/ofl/librebaskerville/OFL.txt) |

## Dependencias de compilación y ejecución

El [archivo Cargo.lock](core/Cargo.lock) fija las versiones de Rust. `cargo-deny` comprueba las licencias del grafo de dependencias conforme a [deny.toml](core/deny.toml).

| Paquetes Rust directos | Licencia declarada |
| --- | --- |
| `automerge`, `harfrust`, `zip` | MIT |
| `flatbuffers` | Apache-2.0 |
| `hex`, `image`, `krilla`, `read-fonts`, `roxmltree`, `serde`, `serde_json`, `sha2`, `tempfile`, `unicode-segmentation` | MIT OR Apache-2.0 |

| Paquetes NuGet directos | Uso y licencia |
| --- | --- |
| `Microsoft.WindowsAppSDK` | Aplicación. Microsoft Software License Terms incluidos en `license.txt` del paquete. |
| `Microsoft.Graphics.Win2D` | Aplicación. El paquete NuGet registra un enlace de licencia en el campo `licenseUrl` de su manifiesto. [Licencia MIT del código fuente](https://github.com/microsoft/Win2D/blob/winappsdk/main/LICENSE.txt) |
| `FlatSharp.Runtime`, `FlatSharp.Compiler` | Interoperabilidad y compilación. Apache-2.0. |
| `xunit`, `xunit.runner.visualstudio` | Pruebas. Apache-2.0. |
| `Microsoft.NET.Test.Sdk`, `DocumentFormat.OpenXml`, `NetArchTest.Rules` | Pruebas. MIT. [Licencia de NetArchTest](https://github.com/BenMorris/NetArchTest/blob/master/LICENSE) |
