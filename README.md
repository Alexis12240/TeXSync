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

El workspace Rust contiene los seis crates. La aplicación WinUI 3 permite editar texto en memoria y ver su proyección en Win2D a través del FFI v1 con FlatBuffers. El CI comprueba las dependencias entre capas, la generación del protocolo y la interoperabilidad Rust/C#.

Para compilar en Windows x64, usa Rust estable con destino MSVC, Visual Studio Build Tools con C++ y el SDK de .NET 10. MSBuild compila y copia `texsync_core.dll` junto a la aplicación.

```powershell
cd desktop
dotnet build --configuration Release /warnaserror
dotnet test --configuration Release --no-build
.\TeXSync.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\TeXSync.App.exe
```

El esquema FlatBuffers se comparte entre Rust y C#. Para actualizar el código Rust tras cambiarlo, ejecuta `pwsh -File tools/Update-Protocol.ps1` desde la raíz con `flatc` 25.2.10 disponible. MSBuild genera C# durante la compilación.

La [especificación técnica v1.2](docs/architecture/TeXSync_Arquitectura.tex) está disponible también en [PDF](docs/architecture/Texsync%20Arquitectura.pdf). Consulta [AGENTS.md](AGENTS.md) para las reglas de implementación y el [ADR del FFI v1](docs/adr/ADR-0001-contrato-binario-ffi-v1.md) para la decisión del puente Rust/C#.
