# TeXSync

Entorno nativo de edición documental WYSIWYG para Windows con núcleo en **Rust**, interfaz nativa en **C# .NET (WinUI 3 / WPF)**, compatibilidad bidireccional en tiempo real con **Word (`.docx`)**, **PowerPoint (`.pptx`)** y **PDF**, colaboración P2P gratuita mediante **WebRTC + CRDTs**, modo offline local y descarga progresiva de paquetes.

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

1. Inicializa Git y sube este repositorio base a GitHub:
   ```bash
   git init
   git add .
   git commit -m "chore: initial TeXSync architecture, governance, and UI design baseline"
   git branch -M main
   git remote add origin https://github.com/<tu-usuario>/texsync.git
   git push -u origin main
   ```
2. Abre el proyecto en **Codex** (leerá `AGENTS.md` automáticamente) y comienza por la **Fase 1**: workspace de Rust en `core/`, contrato FFI en `texsync-ffi`, solución C# en `desktop/` y pipeline de CI.
