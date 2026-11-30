# TeXSync

Entorno nativo de edición documental WYSIWYG para Windows con núcleo en **Rust**, interfaz nativa en **WinUI 3 (C# .NET 8+)**, importación y exportación de **Word (`.docx`)** y **PowerPoint (`.pptx`)**, y vista previa **PDF** editable con exportación, colaboración P2P gratuita mediante **WebRTC + CRDTs**, modo offline local y descarga progresiva de paquetes.

## Estructura base del repositorio

```text
texsync/
├── AGENTS.md                              # Reglas vinculantes de arquitectura y CI (Día 0)
├── README.md                              # Resumen del proyecto
├── .gitignore                             # Reglas para Rust, C# .NET y LaTeX
└── docs/
    ├── architecture/
    │   └── TeXSync_Arquitectura.tex       # Especificación técnica maestra (LaTeX)
    ├── design/
    │   ├── DESIGN.md                      # Sistema de diseño "Calma Editorial" y prompt Stitch
    │   └── TeXSync_UI_Prototype.html      # Prototipo interactivo de interfaz
    └── adr/                               # Registro de Decisiones de Arquitectura (ADRs)
```

## Primer lote de Fase 1

El workspace Rust contiene los seis crates. La aplicación WinUI 3 permite editar texto en memoria y ver su proyección en Win2D a través del FFI v1 con FlatBuffers.

Para compilar en Windows x64, usa Rust estable con destino MSVC, Visual Studio Build Tools con C++ y el SDK de .NET 10. MSBuild compila y copia `texsync_core.dll` junto a la aplicación.

```powershell
cd desktop
dotnet build --configuration Release /warnaserror
dotnet test --configuration Release --no-build
.\TeXSync.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\TeXSync.App.exe
```

El esquema FlatBuffers se comparte entre Rust y C#. MSBuild genera C# durante la compilación. Para regenerar el código Rust tras cambiar el esquema, usa el comando `protocol` de `TeXSync.Tools.exe` con `flatc` 25.2.10.

## Avance de Fase 2

El launcher permite crear proyectos, abrir recientes e importar Word o PowerPoint. Los proyectos organizan archivos y figuras en una carpeta. El editor combina vistas de LaTeX, Word, PowerPoint y PDF. La importación conserva contenido estructurado que TeXSync admite, como tablas e imágenes. Las construcciones LaTeX que exceden el modelo editable se pueden consultar en la salida compilada.

Para compilar fuentes LaTeX completas, TeXSync detecta un motor local o permite instalar una base de TinyTeX. La [decisión de preparación del motor](docs/adr/ADR-0016-motor-latex-y-preparacion.md) describe la instalación y la ampliación por paquetes.

Las referencias de interfaz están disponibles en los prototipos [v3](docs/design/TeXSync_UI_Prototype_v3rev.html), [v4](docs/design/texsync_prototipo_interactivo_v4_temas_oscuros_y_fuentes.html) y [v5](docs/design/texsync_prototipo_interactivo_v5_launcher_editor.html). Los recursos de marca y sus usos se documentan en el [paquete de iconos](texsync-icon-pack/ICON_USAGE.md).

## Inicio de Fase 3

El cuerpo de texto usa un CRDT dentro de `texsync-ir`. Las pruebas de `texsync-sync` bifurcan el mismo documento, aplican cambios a cada réplica y comprueban que converjan al intercambiar los cambios ausentes. El [ADR de convergencia](docs/adr/ADR-0002-convergencia-de-texto.md) registra el contrato en memoria.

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

La [especificación técnica v1.2](docs/architecture/TeXSync_Arquitectura.tex) está disponible también en [PDF](docs/architecture/TeXSync_Arquitectura.pdf). Consulta [AGENTS.md](AGENTS.md) para las reglas de implementación y el [ADR del FFI v1](docs/adr/ADR-0001-contrato-binario-ffi-v1.md) para la decisión del puente Rust/C#.
