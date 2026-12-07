# Guía de Benchmarks Reproducibles en Windows (`main` vs `v4/p0-foundation`)

> **Regla estricta del proyecto:** Este harness **no utiliza scripts `.ps1`** ni invocaciones de PowerShell. Todos los pasos emplean comandos reproducibles con `dotnet`, `cargo`, `flutter` y utilidades estándar de consola Windows (`cmd.exe` / `tasklist` / `dir`).

---

## 1. Requisitos Previos y Condiciones de Entorno

Ejecuta las mediciones en el **mismo equipo Windows 11 x64**, bajo plan de energía **Alto rendimiento**, sin compilaciones ni aplicaciones pesadas en segundo plano. Registra antes de empezar:

```cmd
git rev-parse --short HEAD
rustc --version
cargo --version
flutter --version
dotnet --version
```

Corpus estandarizado utilizado en ambas ramas:
- `benchmarks/corpus/thesis_sample.tex` (UTF-8 español, ecuaciones `amsmath`, matriz, `tikzpicture` `RawTex`, tabla `booktabs` y citas).
- `benchmarks/corpus/references.bib` (6 entradas BibTeX enlazadas).

---

## 2. Validación de Compilación y Suites de Prueba (Previo a Medir)

Antes de capturar métricas de rendimiento, verifica que los tests y herramientas compilen limpios:

```cmd
dotnet run --project tools/TeXSync.Tools -- verify
cargo test --workspace
cargo test --workspace --test p0_foundation_e2e
cd ui && flutter analyze && flutter test test/p0_foundation_widget_test.dart && cd ..
```

---

## 3. Medición de Tamaño Release (Núcleo Rust + App Windows)

Ejecuta en `main` (`bf505a3`) y luego repite exactamente en `v4/p0-foundation`:

```cmd
cd core
cargo build --release --workspace
cd ..\ui
flutter build windows --release --tree-shake-icons
cd ..
```

Inspección de tamaños en bytes (sin `.ps1`):

```cmd
dir /s ui\build\windows\x64\runner\Release
dir core\target\release\*.dll core\target\release\*.exe
```

Si `tools/TeXSync.Tools` está disponible en la rama, ejecuta el recolector de métricas integrado:

```cmd
dotnet run --project tools/TeXSync.Tools -- bench-size --dir ui\build\windows\x64\runner\Release
```

**Objetivo v4:** ≤ 35 MB descomprimido (sin TinyTeX) y ≤ 18 MB empaquetado.

---

## 4. Micro-benchmarks del Núcleo Rust (`criterion`)

Registra la línea base en `main` (o en el commit anterior) y compárala contra `v4/p0-foundation` usando el mismo corpus `benchmarks/corpus/thesis_sample.tex`:

```cmd
cd core
cargo bench --workspace -- --save-baseline main_bf505a3
```

Tras cambiar a `v4/p0-foundation`:

```cmd
cd core
cargo bench --workspace -- --baseline main_bf505a3 --save-baseline v4_p0_foundation
```

Rutas críticas a registrar en la tabla comparativa:
1. `open_latex` sobre `benchmarks/corpus/thesis_sample.tex`
2. `apply_text_edit` (inserción incremental al inicio, medio y final del documento)
3. `render_display_list` + `hit_test`
4. `export_pdf` (`%PDF-1.7` con validación de geometría finita)
5. `DocxCodec` y `PptxCodec` round-trip con Deflate y preservación de `RawTex`/`OoxmlBag`

**Objetivos v4:** tecla → `DisplayList` p50 ≤ 4 ms / p95 ≤ 12 ms / p99 ≤ 16 ms; exportación PDF 50 págs. ≤ 250 ms; round-trip OOXML ≤ 150 ms.

---

## 5. Cold Start y Consumo de RAM (Reposo y Bajo Carga)

### 5.1 Cold Start (tiempo hasta el primer frame)
1. Instrumenta o activa la marca de primer frame (`TEXSYNC_LOG_FIRST_FRAME=1`) en la ejecución Release para imprimir el timestamp de `WidgetsBinding.instance.addPostFrameCallback`.
2. Ejecuta 5 corridas independientes en `cmd.exe` (descartando la primera si mides *warm start*, o tras limpiar caché de disco para *cold start*) y registra la mediana:

```cmd
set TEXSYNC_LOG_FIRST_FRAME=1
echo %TIME% && start "" /b ui\build\windows\x64\runner\Release\texsync_ui.exe
```

**Objetivo v4:** Cold Start ≤ 600 ms.

### 5.2 RAM en reposo y bajo carga (`tasklist` / `dotnet`)
Espera 5 segundos tras el arranque en reposo (sin documento abierto) y consulta el uso de memoria del proceso:

```cmd
tasklist /FI "IMAGENAME eq texsync_ui.exe" /FO TABLE /V
```

Luego abre `benchmarks/corpus/thesis_sample.tex`, alterna entre los 4 visores (`LaTeX`, `Word`, `PowerPoint`, `PDF`), ejecuta 50 ediciones incrementales y vuelve a medir:

```cmd
tasklist /FI "IMAGENAME eq texsync_ui.exe" /FO TABLE /V
```

**Objetivos v4:** RAM en reposo ≤ 120 MB; RAM bajo carga ≤ 300 MB; CPU en reposo ≤ 0.5 %.

---

## 6. Perfilado de FPS y Latencia UI en Flutter (`--profile`)

```cmd
cd ui
flutter run -d windows --profile
```

Abre Flutter DevTools (*Performance Overlay*) y mide p50/p95/p99 de *UI thread* y *Raster thread* durante:
1. 100 pulsaciones continuas sobre `benchmarks/corpus/thesis_sample.tex`.
2. Cambio rápido entre visores (`SegmentedButton` y `Ctrl+1`..`Ctrl+4`).
3. Desplazamiento y barrido de ratón (*hover*) sobre el lienzo `DisplayListPainterV2` (verificando 0 fugas de `TextPainter` y ≥ 60 FPS constantes, < 16.6 ms por frame).

---

## 7. Plantilla de Registro de Resultados (`main` vs `v4/p0-foundation`)

Completa esta tabla con mediciones reales en Windows antes de aprobar el cierre de P0 Foundation en [`docs/audit/P0_QUALITY_GATE_CHECKLIST.md`](../../docs/audit/P0_QUALITY_GATE_CHECKLIST.md):

| Métrica | `main` (`bf505a3`) | `v4/p0-foundation` | Objetivo v4 | Cumple |
|---|---:|---:|---:|:---:|
| Tamaño Release descomprimido (MB) | *Por medir* | *Por medir* | ≤ 35 MB | [ ] |
| Cold Start hasta primer frame (ms) | *Por medir* | *Por medir* | ≤ 600 ms | [ ] |
| RAM en reposo — Working Set (MB) | *Por medir* | *Por medir* | ≤ 120 MB | [ ] |
| RAM bajo carga — Working Set (MB) | *Por medir* | *Por medir* | ≤ 300 MB | [ ] |
| Latencia `criterion` tecla → `DisplayList` p99 (ms) | *Por medir* | *Por medir* | ≤ 16 ms | [ ] |
| Exportación PDF vectorial (ms) | *Por medir* | *Por medir* | ≤ 250 ms | [ ] |
| Round-trip `.docx` / `.pptx` (ms) | *Por medir* | *Por medir* | ≤ 150 ms | [ ] |
| FPS en scroll/hover (`flutter --profile`) | *Por medir* | *Por medir* | ≥ 60 FPS | [ ] |
