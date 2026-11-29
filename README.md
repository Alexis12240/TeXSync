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

## Cómo empezar (Fase 1)

El primer hito comprende el workspace Rust en `core/`, el contrato FFI v1 con FlatBuffers, la solución WinUI 3 con Win2D en `desktop/` y las verificaciones de arquitectura en CI.

La [especificación técnica v1.2](docs/architecture/TeXSync_Arquitectura.tex) está disponible también en [PDF](docs/architecture/Texsync%20Arquitectura.pdf). Consulta [AGENTS.md](AGENTS.md) para las reglas de implementación y el [ADR del FFI v1](docs/adr/ADR-0001-contrato-binario-ffi-v1.md) para la decisión del puente Rust/C#.
