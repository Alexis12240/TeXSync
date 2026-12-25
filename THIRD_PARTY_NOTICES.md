# Avisos de terceros de TeXSync

El código original de TeXSync se publica bajo [Apache License 2.0](LICENSE). Los componentes de terceros conservan sus propias licencias.

## Dependencias

`Directory.Packages.props` fija las versiones de todos los paquetes NuGet.

| Paquete | Uso | Licencia |
| --- | --- | --- |
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent | Interfaz de la aplicación | MIT |
| Avalonia.AvaloniaEdit | Editor del código LaTeX | MIT |
| SkiaSharp, HarfBuzzSharp (vía Avalonia) | Dibujo y maquetación de texto | MIT |
| DocumentFormat.OpenXml | Validador y generador de corpus (solo herramientas y pruebas) | MIT |
| bblanchon.PDFium.Win32, .Linux y .macOS | Binarios de [PDFium](https://pdfium.googlesource.com/pdfium/), para dibujar figuras en PDF y abrir archivos PDF | Apache-2.0 (PDFium y sus componentes: BSD-3-Clause, Apache-2.0 y otras permisivas) |
| xunit.v3, xunit.runner.visualstudio | Pruebas | Apache-2.0 |

## Diccionarios

En `src/TeXSync.Spelling/Dictionaries`, sin modificar, de los [repositorios de diccionarios de LibreOffice](https://github.com/LibreOffice/dictionaries). Junto a ellos van sus avisos de licencia. `es_propias.dic` es de TeXSync: palabras de trabajos académicos que a ese le faltan.

| Diccionario | Uso | Licencia |
| --- | --- | --- |
| Español (México), `es_MX`, del proyecto RLA-ES | Ortografía en español | Triple licencia GPL 3+, LGPL 3+ o MPL 1.1+; TeXSync lo usa bajo MPL 1.1 |
| Inglés (EE. UU.), `en_US`, de SCOWL y Hunspell | Ortografía en inglés | Licencia de SCOWL (permisiva, tipo BSD); ver `en_US_README.txt` |

## Geometría de las formas de Office

`src/TeXSync.Formats.OpenXml/PresetShapes.txt` describe las formas predefinidas de DrawingML con las fórmulas y constantes de la norma [ECMA-376](https://ecma-international.org/publications-and-standards/standards/ecma-376/), parte 1, © Ecma International. No es una copia de su archivo XML: está escrito a mano, en otra notación y con partes simplificadas. El [aviso de derechos de Ecma](https://ecma-international.org/policies/by-ipr/ecma-text-copyright-policy/) permite las obras que usan la especificación en productos conformes al implementar su funcionalidad, también copiándola en todo o en parte, si conservan el aviso.

## Tipos de letra

En `src/TeXSync.Rendering/LatinModern`, sin modificar, de [Latin Modern](https://ctan.org/pkg/lm). Es solo una parte de la obra, que está completa en ese enlace. Junto a ellos van su licencia y un aviso.

| Letra | Uso | Licencia |
| --- | --- | --- |
| Latin Modern 2.004, de B. Jackowski y J. M. Nowacki (GUST) | La letra de los documentos de LaTeX | GUST Font License 1.0 (LPPL 1.3c o posterior) |

En `src/TeXSync.App/Assets/Fonts`, sin modificar y con su licencia al lado.

| Recurso | Uso | Licencia |
| --- | --- | --- |
| [Material Symbols](https://fonts.google.com/icons) | Iconos de toda la interfaz | Apache-2.0 |
| [OpenMono](https://github.com/anomalyco/openmono) | Letra del código LaTeX | SIL Open Font License 1.1 |
| [STIX Two Text](https://github.com/stipub/stixfonts) | Títulos de la interfaz | SIL Open Font License 1.1 |

## Lo que se descarga aparte

TeXSync no incluye ni reparte LaTeX. Si se pide, descarga de su sitio oficial [TinyTeX](https://github.com/rstudio/tinytex-releases) (GPL-2.0; cada paquete de TeX Live, con su propia licencia) y lo usa como un programa aparte.
