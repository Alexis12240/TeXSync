# TeXSync

Entorno nativo de edición documental WYSIWYG para Windows con núcleo en **Rust** e interfaz en **WinUI 3 (C# .NET 10)**. Permite trabajar con proyectos locales, importar y exportar el contenido admitido de **Word (`.docx`)** y **PowerPoint (`.pptx`)**, y editar documentos de TeXSync desde su vista previa **PDF** y exportarlos.

## Estructura base del repositorio

```text
texsync/
├── AGENTS.md                 # Reglas de arquitectura y verificación local
├── core/                     # Workspace Rust con seis crates
├── desktop/                  # WinUI 3, Interop y pruebas .NET
├── docs/
│   ├── architecture/         # Especificación técnica
│   ├── design/               # Sistema visual y prototipos
│   └── adr/                  # Registro de decisiones de arquitectura
├── tools/
│   └── TeXSync.Tools/        # Verificación, protocolo y hook local
└── texsync-icon-pack/        # Recursos gráficos de referencia
```

## Desarrollo local

El workspace Rust contiene los seis crates. La aplicación WinUI 3 permite editar texto en memoria y ver su proyección en Win2D a través del FFI v1 con FlatBuffers.

Para compilar en Windows x64, usa Rust estable con destino MSVC, Visual Studio Build Tools con C++ y el SDK de .NET 10. MSBuild compila y copia `texsync_core.dll` junto a la aplicación.

```powershell
cd desktop
dotnet build --configuration Release /warnaserror
dotnet test --configuration Release --no-build
.\TeXSync.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\TeXSync.App.exe
```

El esquema FlatBuffers se comparte entre Rust y C#. MSBuild genera C# durante la compilación. Tras cambiar el esquema, ejecuta `dotnet run --project tools/TeXSync.Tools -- protocol` desde la raíz con `flatc` 25.2.10.

## Avance de Fase 2

El launcher permite crear proyectos, abrir recientes e importar Word o PowerPoint. Los proyectos organizan archivos y figuras en una carpeta. El editor combina vistas de LaTeX, Word, PowerPoint y PDF. La importación conserva contenido estructurado que TeXSync admite, como tablas e imágenes. La exportación a `.pptx` admite texto, figuras y tablas. Los documentos con ecuaciones o citas requieren otro formato. Las construcciones LaTeX que exceden el modelo editable se pueden consultar en la salida compilada.

Para compilar fuentes LaTeX completas, TeXSync detecta un motor local o permite instalar una base de TinyTeX. La [decisión de preparación del motor](docs/adr/ADR-0016-motor-latex-y-preparacion.md) describe la instalación y la ampliación por paquetes.

Las referencias de interfaz están disponibles en los prototipos [v3](docs/design/TeXSync_UI_Prototype_v3rev.html), [v4](docs/design/texsync_prototipo_interactivo_v4_temas_oscuros_y_fuentes.html) y [v5](docs/design/texsync_prototipo_interactivo_v5_launcher_editor.html). Los recursos de marca y sus usos se documentan en el [paquete de iconos](texsync-icon-pack/ICON_USAGE.md).

## Prototipo Win32 de edición sobre la hoja

El prototipo prueba la edición continua sobre el papel, la cinta adaptable de TeXSync, los menús y el catálogo Material Symbols Outlined. Comparte el núcleo Rust con WinUI a través de `TeXSync.Interop`. WinUI sigue siendo la aplicación principal.

Desde la raíz del repositorio, usa el mismo entorno Windows x64 con las herramientas C++ y el SDK de Windows para compilar el prototipo y obtener la ruta del ejecutable.

```text
dotnet run --project tools/TeXSync.Tools -- win32-preview
dotnet run --project tools/TeXSync.Tools -- win32-preview --smoke
```

[Estado y trabajo pendiente del prototipo](docs/design/ESTADO_PROTOTIPO_WIN32.md) · [Decisión de arquitectura](docs/adr/ADR-0023-prototipo-superficie-win32.md) · [Catálogo de iconos](texsync-icon-pack/Ribbon/README.md)

## Colaboración prevista para Fase 3

La edición y el guardado de proyectos funcionan en local. El cuerpo de texto usa un CRDT dentro de `texsync-ir`. Las pruebas de `texsync-sync` bifurcan el documento en memoria y comprueban la convergencia tras intercambiar deltas. El transporte entre equipos mediante WebRTC, la presencia y el registro offline en SQLite quedan diferidos mientras se consolidan los visores locales. [ADR de convergencia](docs/adr/ADR-0002-convergencia-de-texto.md)

## Verificación local

Desde la raíz de TeXSync, ejecuta la herramienta local.

```text
dotnet run --project tools/TeXSync.Tools -- verify
```

La herramienta comprueba la arquitectura, el protocolo generado, Cargo, Clippy, formato, dependencias y las pruebas de WinUI y del ABI. Usa Rust, .NET, `flatc` 25.2.10 y `cargo-deny` ya disponibles. Si alguna herramienta está fuera del PATH, indica su ruta con `--flatc`, `--rustfmt` o `--cargo-deny`. El comando `protocol` también acepta `--flatc` y `--rustfmt`.

`verify` se detiene ante el primer fallo. Con `--continue-on-error` completa las comprobaciones independientes y devuelve un código distinto de cero si alguna falla. Las pruebas de .NET requieren un build Release correcto. Las consultas breves tienen un límite de 30 segundos. La generación y el formato tienen dos minutos, y los builds y las pruebas tienen 15 minutos por subproceso.

Para ejecutar `verify` automáticamente antes de cada push, instala el hook local.

```text
dotnet run --project tools/TeXSync.Tools -- install-hooks
```

El instalador usa la ruta de hooks definida por Git y conserva cualquier `pre-push` existente. Funciona desde un worktree vinculado. Los argumentos opcionales `--flatc`, `--rustfmt` y `--cargo-deny` se guardan en el hook si se proporcionan al instalarlo.

La especificación v1.2 conserva el diseño de partida y la hoja de ruta. Las reglas de implementación y las decisiones vigentes están en AGENTS.md y en el índice de ADR. [Especificación LaTeX](docs/architecture/TeXSync_Arquitectura.tex) · [PDF de referencia](docs/architecture/TeXSync_Arquitectura.pdf) · [AGENTS.md](AGENTS.md) · [Índice de ADR](docs/adr/README.md)

La guía de contribución reúne los requisitos del entorno y el flujo para preparar y verificar cambios. [Guía de contribución](CONTRIBUTING.md)

## Licencia y comunidad

Copyright 2026 Oliver Alexis Guadalupe Díaz Pérez (Alexis12240). El código original de TeXSync se publica bajo Apache License 2.0. [Licencia](LICENSE) · [Avisos de terceros](THIRD_PARTY_NOTICES.md)

Consulta las reglas de convivencia y los canales de reporte del proyecto. [Código de conducta](CODE_OF_CONDUCT.md) · [Política de seguridad](SECURITY.md)
