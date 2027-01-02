# TeXSync

Editor de documentos nativo, libre y autoalojado. Escribes en LaTeX y trabajas el mismo documento como Word (`.docx`), PowerPoint (`.pptx`) y PDF, en ambos sentidos. Está hecho en **C# .NET 10** con interfaz **Avalonia** (dibujada con Skia, sin HTML ni WebView) y funciona en Windows, macOS y Linux.

> **Reescritura en curso.** La versión anterior (núcleo Rust + WinUI 3) se retiró: compilar ocupaba más de 1,6 GB por proyecto y cada cambio exigía recompilar. Su historia sigue en Git. [Decisión del nuevo stack](docs/adr/ADR-0019-stack-dotnet-avalonia.md)

## Hoja de ruta

1. **Base y compatibilidad (en curso).** Modelo documental único, Word sin pérdidas y banco de fidelidad medible.
2. **Vistas bidireccionales.** LaTeX ↔ modelo ↔ Word/PowerPoint, vista y edición PDF, interfaz completa con íconos Material Symbols y editor de código con OpenMono.
3. **Instalador y versiones.** Ejecutable nativo (Native AOT) con instalador gratuito, que ofrece un LaTeX pequeño, actualizaciones por GitHub e historial por documento. [Cómo se publica](docs/publicar.md)
4. **Colaboración en tiempo real**, sin servidor de pago.

## Estructura

```text
TeXSync.slnx
├── src/
│   ├── TeXSync.Model/          # Modelo documental (AST): la única fuente de verdad. Sin dependencias.
│   ├── TeXSync.Formats.Docx/   # Word ↔ modelo, conservando byte a byte lo que no se edita
│   ├── TeXSync.Formats.Pptx/   # PowerPoint ↔ modelo, con la misma regla
│   ├── TeXSync.Formats.Pdf/    # PDF → modelo: se abre y se guarda en otro formato
│   ├── TeXSync.Tex/            # El LaTeX del equipo: compilar, paquetes y errores
│   ├── TeXSync.Collaboration/  # Editar en equipo: juntar cambios y conectarse directo
│   ├── TeXSync.Distribution/   # Versiones, canales firmados e instalación
│   ├── TeXSync.Setup/          # El instalador
│   └── TeXSync.App/            # Aplicación Avalonia
├── tools/TeXSync.Fidelity/     # Banco de fidelidad y generador de corpus
├── tests/TeXSync.Tests/        # Pruebas de ida y vuelta y de arquitectura
└── docs/                       # ADR, especificaciones de UX y prototipos de diseño
```

## Desarrollo

Solo necesitas el [SDK de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).

```text
dotnet build                               # compila todo (unos segundos)
dotnet test                                # pruebas
dotnet watch --project src/TeXSync.App     # abre la app y aplica los cambios al guardar (Hot Reload)
```

Todo lo que genera la compilación va a la carpeta `artifacts/` (unos 50 MB). Borrarla limpia el proyecto por completo. Las librerías de NuGet se descargan una vez en `~/.nuget/packages` y se comparten entre proyectos.

## Banco de fidelidad

Mide cuánto de cada documento se puede editar y comprueba que nada se pierda al abrir y guardar.

```text
dotnet run --project tools/TeXSync.Fidelity -c Release -- generate corpus/gen --pages 1000
dotnet run --project tools/TeXSync.Fidelity -c Release -- check corpus/ --out informe.md
```

Para cada `.docx` comprueba que:

- sin cambios, el archivo guardado es **idéntico byte a byte** al original;
- tras editar texto y formato en uno de cada tres párrafos, el documento vuelve a abrir con el mismo texto y **todas las demás partes** (estilos, imágenes, encabezados, notas...) quedan idénticas;
- el resultado **no añade errores** según el validador del SDK oficial de OpenXML de Microsoft.

Pon tus propios documentos en `corpus/` (está en `.gitignore`, no se suben).

## Licencia y comunidad

Copyright 2026 Oliver Alexis Guadalupe Díaz Pérez (Alexis12240). Publicado bajo Apache License 2.0. [Licencia](LICENSE) · [Avisos de terceros](THIRD_PARTY_NOTICES.md) · [Guía de contribución](CONTRIBUTING.md) · [Código de conducta](CODE_OF_CONDUCT.md) · [Política de seguridad](SECURITY.md)
