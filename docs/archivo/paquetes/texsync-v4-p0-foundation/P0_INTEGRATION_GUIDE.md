# Guía de Integración — `texsync-v4-p0-foundation.zip`

## Flujo recomendado en Git (sobre tu línea base validada `226cc57`)
```bash
git checkout v4/modular-core
git pull origin v4/modular-core
git checkout -b v4/p0-foundation
# Descomprime texsync-v4-p0-foundation.zip sobre la raíz del repositorio
cd core && cargo test --workspace
cd ../ui && flutter pub get && flutter analyze && flutter test
```

## Módulos incluidos por etapa
- **P0.1 (`core/crates/texsync-ir/`):** `limits.rs`, `security.rs`, `atomic_io.rs`, `error.rs` (los 10 controles de seguridad y pruebas negativas).
- **P0.2 (Adaptadores IR sin pérdidas):** `texsync-layout/src/ir_adapter.rs` (`wrap_text_linear` $O(W)$ + `is_finite`), `texsync-ooxml/src/ir_adapter.rs` (`OoxmlBag` + `RawTex` + `texsync-math`), `texsync-sync/src/canonical_engine.rs` (`VecDeque` + rollback sin clonado completo).
- **P0.3 (`core/crates/texsync-ffi/` + `ui/lib/bridge/`):** `SessionManager` conectado a los crates reales (sin parsers/escritores de juguete), `close_session`, `catch_unwind`, FRB 2.9 y `texsync_bridge_contract.dart`.
- **P0.4 (Recuperación selectiva):** `texsync-pkg` (TinyTeX + SHA-256 puro + `LatexCompiler` con `-no-shell-escape`), `texsync-layout/src/synctex.rs` y `texsync-sync/src/automerge_store.rs`.
- **P0.5 (Flutter real sin simulaciones):** `pubspec.yaml` (FRB 2.9, `flutter_localizations`, `file_selector`), `texsync_controller.dart`, `display_list_painter_v2.dart` (caché LRU de `TextPainter` con `.dispose()` + capa separada de hover + `Semantics`) y `texsync_shell_v2.dart` (con `Shortcuts` reales y estado explícito si FFI no está enlazado).
- **P0.6 (Validación y Quality Gate):** `core/tests/p0_foundation_e2e.rs`, `ui/test/p0_foundation_widget_test.dart`, `benchmarks/corpus/`, `tools/benchmarks/README_BENCHMARKS.md` y `docs/audit/P0_QUALITY_GATE_CHECKLIST.md`.
