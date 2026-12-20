# Avisos de terceros de TeXSync

El código original de TeXSync se publica bajo [Apache License 2.0](LICENSE). Los componentes de terceros conservan sus propias licencias.

## Dependencias

`Directory.Packages.props` fija las versiones de todos los paquetes NuGet.

| Paquete | Uso | Licencia |
| --- | --- | --- |
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent | Interfaz de la aplicación | MIT |
| SkiaSharp, HarfBuzzSharp (vía Avalonia) | Dibujo y maquetación de texto | MIT |
| DocumentFormat.OpenXml | Validador y generador de corpus (solo herramientas y pruebas) | MIT |
| bblanchon.PDFium.Win32, .Linux y .macOS | Binarios de [PDFium](https://pdfium.googlesource.com/pdfium/), para dibujar figuras en PDF | Apache-2.0 (PDFium y sus componentes: BSD-3-Clause, Apache-2.0 y otras permisivas) |
| xunit.v3, xunit.runner.visualstudio | Pruebas | Apache-2.0 |

## Previstos para el paso 2

| Recurso | Uso | Licencia |
| --- | --- | --- |
| [Material Symbols](https://fonts.google.com/icons) | Íconos de toda la interfaz | Apache-2.0 |
| [OpenMono](https://github.com/anomalyco/openmono) | Fuente del editor de código LaTeX | SIL Open Font License 1.1 |
