# TeXSync v4 — Paquete Modular Completo (Rust 2024 + Flutter Material Design 3)

## Contenido del paquete
- `core/`: Workspace Rust edition 2024 con 8 crates modulares (`texsync-ir`, `texsync-latex`, `texsync-math`, `texsync-ooxml`, `texsync-bib`, `texsync-layout`, `texsync-sync`, `texsync-ffi`) y 38 pruebas unitarias.
- `ui/`: Aplicación Flutter Desktop con Material Design 3 (`useMaterial3: true`), `material_symbols_icons`, `DisplayListPainter` y los 4 visores (`latex`, `word`, `powerpoint`, `pdf`) más diálogos de Citas y Configuración.
- `docs/adr/ADR-0024-arquitectura-v4-flutter-rust.md`: Registro de decisión arquitectónica v4.

## Primeros pasos en tu equipo (rama `v4/modular-core`)
```bash
git checkout main && git checkout -b v4/modular-core
# Descomprime este ZIP en la raíz del repositorio
cd core && cargo test --workspace
cd ../ui && flutter pub get && flutter run -d windows
```

## Subramas recomendadas por visor
```bash
git branch v4/viewer-latex v4/modular-core
git branch v4/viewer-pdf v4/modular-core
git branch v4/viewer-word v4/modular-core
git branch v4/viewer-powerpoint v4/modular-core
```
