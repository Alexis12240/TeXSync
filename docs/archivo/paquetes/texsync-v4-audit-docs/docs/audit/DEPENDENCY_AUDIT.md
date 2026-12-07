# Auditoría de Dependencias — TeXSync v4 (Rust `Cargo.toml` + Flutter `pubspec.yaml`)

Verificación de dependencias directas, opcionales, redundantes, incompatibles y cumplimiento de licencia **Apache-2.0**.

## 1. Dependencias del Núcleo Rust (`core/`)

### 4.1 Inventario Completo de Dependencias

**Workspace root (`Cargo.toml:27-46`):**
- Internas: los 8 crates `texsync-*`.
- Externas declaradas en `[workspace.dependencies]`: `serde = "1.0"` (`derive`), `serde_json = "1.0"`, `thiserror = "2.0"` (**nunca usada por ningún crate**), `harfrust = "0.1"`, `read-fonts = "0.27"`, `automerge = "0.5"`, `flutter_rust_bridge = "2.9"`.

**Dependencias por crate:**
- **Directas obligatorias externas:** **0** en los 8 crates (100% `std`-only por defecto).
- **Opcionales (behind features):**
  - `texsync-ir`: `serde = "1"`, `serde_json = "1"`, `automerge = "0.5"` *(no usa `workspace = true`)*.
  - `texsync-latex`: `tree-sitter = "0.24"`, `tree-sitter-latex = "0.3"` *(no declaradas en root `Cargo.toml`)*.
  - `texsync-layout`: `serde`, `harfrust`, `read-fonts`, `texsync-ir` (`workspace-ir` **sin uso**).
  - `texsync-bib`: `serde`.
  - `texsync-sync`: `serde`, `automerge` (`automerge-crdt` **sin uso**).
  - `texsync-ffi`: `serde`, `flutter_rust_bridge` (`frb` **sin uso**).
  - `texsync-math`: `tex2word-math = []` *(feature vacía, crate comentado)*.
  - `texsync-ooxml`: `ooxmlsdk = []` *(feature vacía, crate comentado)*.

### 4.2 Estado Real frente a los Requisitos de TeXSync v4

| Dependencia objetivo | Estado en `Cargo.toml` | Uso real en código `.rs` | Diagnóstico |
|---|---|---|---|
| **`ooxmlsdk`** | **Ausente** (comentada en `texsync-ooxml/Cargo.toml:19`; feature `ooxmlsdk = []` vacía) | **Ninguno.** `ooxmlsdk_adapter` (`lib.rs:551`) es un lector ZIP *Store-only* escrito a mano. | **Simulada / Ausente.** |
| **`tex2word-math`** | **Ausente** (comentada en `texsync-math/Cargo.toml:19`; feature `tex2word-math = []` vacía) | **Ninguno.** `tex2word_adapter` (`lib.rs:36`) solo define un trait y un fallback que llama a `texsync-math` mismo. | **Simulada / Ausente.** |
| **`tree-sitter-latex`** | Opcional (`0.3`) en `texsync-latex/Cargo.toml:16` | Parsea y actualiza `ts_tree`, **pero el resultado se descarta** (`incremental.rs:267-277`). | **Muerta en la práctica + riesgo ABI.** |
| **`automerge`** | Opcional (`0.5`) en `texsync-ir` y `texsync-sync` | En `texsync-ir`: solo mapea 1 enum de 4 variantes (`automerge_bridge.rs:524`). En `texsync-sync`: **0 usos**. | **Cascarón / Sin CRDT real.** |
| **`harfrust`** | Opcional (`0.1` + `read-fonts 0.27`) en `texsync-layout` | Implementado en `page_engine.rs:278-313`, **pero no compila** (falta `read_fonts::TableProvider`). | **Rota en compilación.** |
| **`flutter_rust_bridge`** | Opcional (`2.9`) en `texsync-ffi` | **0 usos** (sin macros `#[frb]`, sin `frb_generated.rs`). | **Declarada pero sin integrar.** |
| **`zip` / `flate2` / `quick-xml`** | **Ausentes** | Reemplazados por lector ZIP sin DEFLATE y escáneres de strings XML. | **Bloqueante para `.docx`/`.pptx` reales.** |

---

---

## 2. Dependencias de la Interfaz Flutter (`ui/pubspec.yaml`)

## 5. Auditoría de Dependencias (`pubspec.yaml`) y Compatibilidad

### Contenido Actual de `pubspec.yaml`
```yaml
environment:
  sdk: '>=3.5.0 <4.0.0'
  flutter: '>=3.24.0'

dependencies:
  flutter:
    sdk: flutter
  material_symbols_icons: ^4.2801.1
  flutter_rust_bridge: ^2.6.0

dev_dependencies:
  flutter_test:
    sdk: flutter
  flutter_lints: ^5.0.0
```

### Hallazgos Críticos

#### A. Incompatibilidades Graves de Compilación vs. Restricciones Declaradas
El archivo declara `flutter: '>=3.24.0'`, pero el código fuente **NO compila en Flutter 3.24.0** (ni siquiera en 3.27 o 3.32) por 3 rupturas de API verificadas:

1. **`DropdownButtonFormField(initialValue: ...)`** — **Requiere Flutter >= 3.35.0**
   - Evidencia: `lib/viewers/pdf/pdf_viewer.dart:68` y `lib/dialogs/settings_dialog.dart:159`.
   - En Flutter 3.24–3.32 este parámetro se llamaba `value:`, por lo que falla en compilación bajo la restricción declarada.
2. **`Color.withValues(alpha: ...)` y `Color.toARGB32()`** — **Requieren Flutter >= 3.27.0**
   - Evidencia: **14 usos** de `.withValues(` en 7 archivos (`display_list_painter.dart`, `citation_dialog.dart`, `m3_theme.dart`, `latex_viewer.dart`, `pdf_viewer.dart`, `powerpoint_viewer.dart`, `word_viewer.dart`) y **1 uso** de `.toARGB32()` en `display_list_painter.dart:246`.
3. **`CardThemeData` y `DialogThemeData` en `ThemeData`** — **Requieren Flutter >= 3.29 / 3.32**
   - Evidencia: `lib/theme/m3_theme.dart:200` (`cardTheme: CardThemeData(...)`) y `lib/theme/m3_theme.dart:211` (`dialogTheme: DialogThemeData(...)`). En Flutter 3.24 `ThemeData` esperaba `CardTheme` y `DialogTheme`.

#### B. Auditoría de Dependencias Presentes
- **`material_symbols_icons: ^4.2801.1`**: Única dependencia externa usada realmente (importada en 7 archivos). **Advertencia de peso:** empaqueta fuentes TTF completas de Material Symbols (varios MB en el bundle de escritorio si no se realiza tree-shaking de iconos con `--tree-shake-icons`).
- **`flutter_rust_bridge: ^2.6.0`**: **Dependencia muerta** (0 importaciones). Además, no incluye el acompañante `ffi` / `rust_lib_*` ni configuración `flutter_rust_bridge.yaml`.
- **`flutter_lints: ^5.0.0`**: Declarada en `dev_dependencies`, pero **inactiva** porque falta `analysis_options.yaml`.

#### C. Infraestructura y Dependencias Faltantes para un Producto Desktop Real
1. **Runners y configuración de proyecto ausentes:** No existen `windows/`, `linux/`, `macos/`, `test/`, `analysis_options.yaml`, `l10n.yaml` ni `pubspec.lock`.
2. **Fuentes tipográficas no empaquetadas:** `m3_theme.dart:46` solicita `JetBrains Mono` y `display_list.dart` solicita `Segoe UI` y `Georgia`, pero `pubspec.yaml` no declara ningún asset `fonts:`; en Linux/macOS caerá a fuentes de respaldo del sistema.
3. **Dependencias esenciales ausentes según la arquitectura TeXSync v4:**
   - **Integración Rust:** `lib/bridge/` generado por `flutter_rust_bridge_codegen` + paquete/plugin `rust_builder` (o `cargokit`) para compilar y enlazar la librería dinámica (`.dll`/`.so`/`.dylib`).
   - **Gestión de estado:** `flutter_riverpod` (o `provider`/`bloc`) para desacoplar estado de `TeXSyncShell` y suscribirse a streams Rust.
   - **Persistencia local y archivos de escritorio:** `file_selector` (o `file_picker`) para abrir/guardar `.tex`/`.docx`/`.pptx`/`.pdf`/`.bib`, `path_provider` y `shared_preferences` (o persistencia vía Rust).
   - **Ventana de escritorio:** `window_manager` (título dinámico, tamaño mínimo de ventana para evitar overflows, confirmación al cerrar con cambios sin guardar).
   - **Internacionalización:** `flutter_localizations` (`sdk: flutter`) + `intl`.
   - **Red (si DOI se resuelve desde Dart en lugar de Rust):** `http` o `dio` (o delegar explícitamente a `reqwest` en Rust vía FFI).
   - **Renderizado PDF real (si no se rasteriza desde Rust):** `pdfrx` o `pdfx` (o `ui.Image` desde bytes RGBA enviados por Rust).

---

---

## 3. Verificación de Compatibilidad de Licencias (Apache-2.0)

| Dependencia (actual o planificada) | Licencia | Compatible con Apache-2.0 | Nota |
|---|---|---|---|
| `automerge`, `harfrust`, `read-fonts`, `serde`, `serde_json`, `thiserror`, `zip`, `flate2`, `quick-xml`, `roxmltree` | MIT / Apache-2.0 | **Sí** | Compatibles para enlace estático/dinámico. |
| `tree-sitter`, `tree-sitter-latex`, `tex2word-math`, `ooxmlsdk`, `flutter_rust_bridge` | MIT / Apache-2.0 | **Sí** | Compatibles con `THIRD_PARTY_NOTICES.md`. |
| `material_symbols_icons` (Google Material Symbols) | Apache-2.0 | **Sí** | Usar `--tree-shake-icons` en builds Release. |
| `Pandoc` (descartado) | GPL-2.0+ | **No (enlace directo)** | Confirmado fuera del núcleo; evitar dependencia directa. |
