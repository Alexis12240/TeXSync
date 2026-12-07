# Prompt Maestro de Codex — Rama `fix/auditoria-y-opensource` (TeXSync)

Copia y pega este prompt en Codex dentro de tu repositorio local después de ejecutar:

```powershell
git checkout -b fix/auditoria-y-opensource
# Descomprime el contenido de este ZIP en la raiz del repositorio (LICENSE, SECURITY.md, CODE_OF_CONDUCT.md, CONTRIBUTING.md, THIRD_PARTY_NOTICES.md, docs/adr/README.md, tools/install-hooks.ps1)
```

---

## Prompt para Codex

Trabaja exclusivamente en la rama actual `fix/auditoria-y-opensource` del repositorio `TeXSync`.
**Restricción obligatoria:** NO crees `.github/workflows/ci.yml` ni ningún archivo de GitHub Actions; toda la verificación debe ejecutarse localmente vía `TeXSync.Tools verify` y el hook local `tools/install-hooks.ps1`.

Aplica los siguientes 13 bloques de corrección verificados en auditoría y al final valida todo con `dotnet run --project tools/TeXSync.Tools -- verify`:

### Bloque A · Núcleo Rust y Seguridad FFI (`core/`)

1. **Corregir bug crítico de TinyTeX en `core/crates/texsync-pkg/src/engine.rs` y `Cargo.toml`:**
   - En `engine.rs`, `BUNDLE` descarga `TinyTeX-1-windows-v2026.11.zip`, pero actualmente se guarda como `tinytex.exe` (~L116) y se intenta ejecutar con `-y` (~L157).
   - Agrega el crate `zip` a `core/crates/texsync-pkg/Cargo.toml` usando **exactamente la misma versión** que declara `core/crates/texsync-io/Cargo.toml` (obligatorio para cumplir `multiple-versions = "deny"` en `core/deny.toml`).
   - Guarda el archivo descargado como `tinytex.zip`, verifica su SHA-256, y extráelo con `zip::ZipArchive` validando cada entrada con `enclosed_name()` (protección contra *path traversal*) y límites de tamaño. Revisa si `--max-filesize` (80 MB) da margen suficiente o ajústalo de forma segura.
   - Añade pruebas unitarias en `texsync-pkg` (validación de extracción ZIP segura, rechazo de `../` y verificación de lista blanca en `package_for_missing_file`).

2. **Blindar concurrencia y destructores en `core/crates/texsync-ffi/src/lib.rs`:**
   - Envuelve `Document` en `Mutex<Document>` dentro de `TsDocHandle` para eliminar el riesgo de *aliasing* mutable (`&mut TsDocHandle`) / UB si WinUI 3 invoca `ts_doc_dispatch` y `ts_doc_render` concurrentemente.
   - Maneja `PoisonError` devolviendo `TsResultCode::InternalError`.
   - Envuelve `ts_buffer_free` y `ts_doc_free` en `std::panic::catch_unwind(AssertUnwindSafe(...))`.

3. **Guardas contra *panics* y pruebas en `core/crates/texsync-layout/`:**
   - En `core/crates/texsync-layout/src/pdf.rs` (~L344, `LineBuilder::table`), valida `if table.is_empty()` antes de indexar `table[0].len()`.
   - En `core/crates/texsync-layout/src/formula.rs` (`fraction()`), valida `!line.runs.is_empty()` antes de indexar `line.runs[0]`.
   - Añade pruebas unitarias base en `texsync-layout` cubriendo tablas vacías, fórmulas vacías/fracciones y ajuste básico de líneas.

4. **Correcciones de anclas y fórmulas en `core/crates/texsync-ir/`:**
   - En `core/crates/texsync-ir/src/academic.rs` (~L666–682, `resolve_anchor`), corrige la deriva de 1 carácter cuando el carácter inmediatamente anterior al ancla se elimina concurrentemente.
   - En `core/crates/texsync-ir/src/math.rs` (`math_label`), diferencia claramente subíndices (`_`) de superíndices (`^`) en scripts complejos.
   - Añade pruebas unitarias en `academic.rs` y `math.rs`.

### Bloque B · Estabilidad P0/P1 en WinUI 3 e Interop (`desktop/`)

5. **Protección global y contra crashes `async void`:**
   - En `desktop/TeXSync.App/App.xaml.cs`, registra `this.UnhandledException` para evitar cierres silenciosos y observar errores de `ProjectShellAssociation.Register`.
   - En `MainWindow.Project.cs`, `MainWindow.Latex.cs`, `MainWindow.Review.cs`, `MainWindow.WordRibbon.cs`, `MainWindow.Launcher.cs`, `MainWindow.LatexSetup.cs`, `MainWindow.Slides.cs` y `MainWindow.WordDocument.cs`, envuelve todos los timers y manejadores `async void` (incluyendo `OnWindowClosing` y `PasteImage` en `MainWindow.WorkspaceMedia.cs`) en un helper `SafeFireAndForget` o `try/catch (Exception)` que reporte el error limpiamente en el estado de la UI sin derribar el proceso.

6. **Fuga de recursos Win2D al cerrar (`MainWindow.xaml.cs`):**
   - En `MainWindow.OnClosed` (~L548–551), además de `pane.PdfCanvas.RemoveFromVisualTree()`, llama también a `pane.PreviousCanvas.RemoveFromVisualTree()` y `pane.NextCanvas.RemoveFromVisualTree()`.

7. **Guardas de rango en colecciones vacías o desfasadas:**
   - `MainWindow.Slides.cs` (~L53): verifica `slides.Count == 0` antes de `Math.Clamp(pane.SelectedSlide, 0, slides.Count - 1)`.
   - `MainWindow.Cards.cs` (~L178 y L268): verifica `table.Rows.Count > 0` antes de indexar `table.Rows[0]`.
   - `MainWindow.Explorer.cs` (~L131): verifica `index >= 0 && index < elements.Count` antes de indexar `document.ReadAcademicElements()[index]`.

8. **Desacoplar `CanvasControl.Draw` en `MainWindow.Pdf.cs`:**
   - Saca las 3 llamadas síncronas a `document.RenderPdfPage` y las mutaciones del árbol XAML (`ResizePdf`, `PlacePdfFigures`) fuera del evento `DrawPdf`. Precalcula los snapshots `PdfPreview` en segundo plano (cancelables por generación/versión) y deja `DrawPdf` como dibujado puro sobre la caché ya lista.

9. **Endurecer `TeXSync.Interop` y `Directory.Build.props`:**
   - En `desktop/TeXSync.Interop/TeXSync.Interop.csproj`, cambia FlatSharp de `--deserializers Lazy` a `--deserializers Greedy` para eliminar el riesgo latente de *use-after-free* sobre `NativeBuffer`.
   - En `desktop/TeXSync.Interop/DocumentSession.cs`, verifica `buffer.Pointer != 0` en `NativeBuffer.Dispose`, usa `ArrayPool<byte>.Shared` en `Serialize(Payload)` para reducir presión de GC/LOH, y tipa `TeXSyncNativeException(TsResultCode)` (conservando herencia o compatibilidad con los tests existentes).
   - En `desktop/Directory.Build.props`, agrega `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` y corrige cualquier warning que aparezca.

### Bloque C · CLI, Pruebas, Assets y Documentación

10. **Endurecer `tools/TeXSync.Tools/Program.cs`:**
    - Acepta rango `flatc version 25.2.*` (en vez de cadena exacta `25.2.10`), añade soporte opcional `--rustfmt`, timeouts razonables para subprocesos y bandera `--continue-on-error`.

11. **Limpieza de assets en `desktop/TeXSync.App/TeXSync.App.csproj`:**
    - Consolida el icono de documento `.tsync` dentro de `desktop/TeXSync.App/Assets/Formats/ico/` (eliminando la ruta relativa externa `../../texsync-icon-pack/FileType/TeXSyncDocument.ico`).
    - Verifica con `git grep respuesta_pid.svg` si alguna prueba o demo lo usa; si no es necesario en producción, exclúyelo del comodín `Assets/*` para que no se empaquete en la app.

12. **Prueba de concurrencia/estrés FFI en `desktop/TeXSync.ArchTests/AbiTests.cs`:**
    - Añade un test que ejecute llamadas concurrentes (`Task.WhenAll`) de `SetText` y `Render` sobre la misma `DocumentSession` verificando ausencia de crashes o corrupción.

13. **Cerrar drift en documentación existente:**
    - Actualiza `.NET 8+` -> `.NET 10` en `AGENTS.md`, `README.md` y `docs/design/DESIGN.md`.
    - Documenta `tools/TeXSync.Tools/` y `texsync-icon-pack/` en el árbol de `AGENTS.md` y `README.md`, aclara que la colaboración WebRTC de Fase 3 está diferida mientras se pulen los visores locales, y sustituye la mención a `.github/workflows/ci.yml` por verificación local con `TeXSync.Tools verify` + `tools/install-hooks.ps1`.
    - Actualiza el encabezado de `docs/adr/ADR-0007-archivos-latex-y-anclas-del-esquema.md` indicando que fue parcialmente sustituido por `ADR-0008`, y agrega campo de estado explícito + nota de coexistencia (`MoveFigure` vs `ReanchorFigure`) en `ADR-0017` y `ADR-0018`.

Al finalizar, ejecuta:
```powershell
.\tools\install-hooks.ps1
dotnet run --project tools/TeXSync.Tools -- verify
```
Y confirma que todo compila y pasa en verde sin warnings.
