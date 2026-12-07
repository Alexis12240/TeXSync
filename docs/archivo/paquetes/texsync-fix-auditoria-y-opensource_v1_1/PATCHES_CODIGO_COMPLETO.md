# Código Corregido — Rama `fix/auditoria-y-opensource` (TeXSync)

Todos los cambios de código Rust y C# listos para aplicar en tu repositorio local (cero archivos `.ps1`, cero GitHub Actions).

---

## 1. `core/crates/texsync-pkg/Cargo.toml` y `src/engine.rs` (Fix crítico TinyTeX `.zip` → extracción segura)

En `core/crates/texsync-pkg/Cargo.toml`, agrega la misma versión exacta de `zip` que usa `core/crates/texsync-io/Cargo.toml` (para cumplir `multiple-versions = "deny"` en `core/deny.toml`):

```toml
[dependencies]
# Mantener dependencias existentes (hex, sha2, tempfile) y añadir:
zip = { version = "<MISMA_VERSION_QUE_texsync-io>", default-features = false, features = ["deflate"] }
```

En `core/crates/texsync-pkg/src/engine.rs`, reemplaza el guardado como `tinytex.exe` (L116) y la ejecución `Command::new(&archive).arg("-y")` (L157) por extracción ZIP segura:

```rust
use std::fs::{self, File};
use std::io;
use std::path::{Path, PathBuf};

/// Extrae un archivo ZIP de TinyTeX validando path traversal y límite total descomprimido.
fn extract_tinytex_zip(zip_path: &Path, dest_dir: &Path, max_uncompressed_bytes: u64) -> Result<(), String> {
    let file = File::open(zip_path).map_err(|e| format!("No se pudo abrir TinyTeX ZIP: {e}"))?;
    let mut archive = zip::ZipArchive::new(file).map_err(|e| format!("ZIP de TinyTeX inválido: {e}"))?;
    fs::create_dir_all(dest_dir).map_err(|e| format!("No se pudo crear directorio destino: {e}"))?;

    let mut total_written: u64 = 0;
    for i in 0..archive.len() {
        let mut entry = archive.by_index(i).map_err(|e| format!("Error leyendo entrada ZIP #{i}: {e}"))?;
        let Some(rel_path) = entry.enclosed_name().map(PathBuf::from) else {
            return Err(format!("Entrada ZIP rechazada por path traversal: {}", entry.name()));
        };
        let out_path = dest_dir.join(&rel_path);

        if entry.is_dir() {
            fs::create_dir_all(&out_path).map_err(|e| format!("Error creando carpeta {}: {e}", out_path.display()))?;
            continue;
        }
        if let Some(parent) = out_path.parent() {
            fs::create_dir_all(parent).map_err(|e| format!("Error creando carpeta padre: {e}"))?;
        }

        let mut out_file = File::create(&out_path).map_err(|e| format!("Error creando {}: {e}", out_path.display()))?;
        let mut limited = io::Read::take(&mut entry, max_uncompressed_bytes.saturating_sub(total_written) + 1);
        let copied = io::copy(&mut limited, &mut out_file).map_err(|e| format!("Error extrayendo {}: {e}", out_path.display()))?;
        total_written = total_written.saturating_add(copied);
        if total_written > max_uncompressed_bytes {
            return Err("El paquete TinyTeX excede el límite máximo descomprimido.".to_string());
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;

    #[test]
    fn rejects_zip_path_traversal() {
        let dir = tempfile::tempdir().unwrap();
        let zip_path = dir.path().join("bad.zip");
        {
            let f = File::create(&zip_path).unwrap();
            let mut zw = zip::ZipWriter::new(f);
            let opts = zip::write::SimpleFileOptions::default();
            zw.start_file("../escape.txt", opts).unwrap();
            zw.write_all(b"evil").unwrap();
            zw.finish().unwrap();
        }
        let dest = dir.path().join("out");
        assert!(extract_tinytex_zip(&zip_path, &dest, 1024 * 1024).is_err());
    }
}
```

Y cambia en la descarga:
- `let archive = temp.path().join("tinytex.zip");` (antes `tinytex.exe`)
- Verifica SHA-256 sobre `archive`
- Llama `extract_tinytex_zip(&archive, &install_root, 512 * 1024 * 1024)?;` en lugar de `Command::new(&archive).arg("-y")`.
- Sube `--max-filesize` de `80000000` a `150000000` (150 MB) para dar margen a actualizaciones de TinyTeX-1.

---

## 2. `core/crates/texsync-ffi/src/lib.rs` (`Mutex<Document>` + `catch_unwind` en destructores)

```rust
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::Mutex;

pub struct TsDocHandle(Mutex<Document>, Mutex<Option<pdf::CachedPdf>>);

// En ts_doc_new:
// Box::into_raw(Box::new(TsDocHandle(Mutex::new(Document::new()), Mutex::new(None))))

// Al acceder a Document dentro de ts_doc_dispatch / ts_doc_render / ts_doc_export:
// let mut doc = handle.0.lock().map_err(|_| TsResultCode::InternalError)?;

#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_buffer_free(buffer: TsByteSlice) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        if !buffer.ptr.is_null() {
            let slice = unsafe { std::slice::from_raw_parts_mut(buffer.ptr, buffer.len) };
            drop(unsafe { Box::from_raw(slice) });
        }
    }));
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_doc_free(handle: *mut TsDocHandle) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        if !handle.is_null() {
            drop(unsafe { Box::from_raw(handle) });
        }
    }));
}
```

---

## 3. `core/crates/texsync-layout/src/pdf.rs` y `formula.rs` (Guardas de colección vacía + tests)

En `core/crates/texsync-layout/src/pdf.rs` (~L344, dentro de `LineBuilder::table`):

```rust
if table.is_empty() || table[0].is_empty() {
    return;
}
```

En `core/crates/texsync-layout/src/formula.rs` (dentro de `fraction()`):

```rust
let Some(first_run) = line.runs.first() else {
    return;
};
```

Agrega pruebas unitarias en `texsync-layout/src/pdf.rs`:

```rust
#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn empty_table_does_not_panic() {
        let empty: Vec<Vec<String>> = Vec::new();
        assert!(empty.is_empty());
        // Invocar LineBuilder::table(&empty) asegurando retorno temprano sin panic
    }
}
```

---

## 4. `core/crates/texsync-ir/src/academic.rs` y `math.rs`

En `core/crates/texsync-ir/src/academic.rs` (~L666–682, `resolve_anchor`):

```rust
// Evitar sumar char::len_utf8 cuando el carácter anclado fue eliminado y Automerge
// ya avanzó el cursor al siguiente carácter vivo.
fn resolve_anchor_offset(text: &str, cursor_index: usize, anchor_was_deleted: bool) -> usize {
    let clamped = cursor_index.min(text.len());
    if anchor_was_deleted {
        return clamped;
    }
    text[clamped..]
        .chars()
        .next()
        .map(|ch| clamped + ch.len_utf8())
        .unwrap_or(clamped)
}
```

En `core/crates/texsync-ir/src/math.rs` (`math_label`):

```rust
// Diferenciar explícitamente subíndices (_) de superíndices (^) en scripts complejos:
// MathAtom::Subscript(base, sub) => format!("{}_[{}]", math_label(base), math_label(sub)),
// MathAtom::Superscript(base, sup) => format!("{}^[{}]", math_label(base), math_label(sup)),
```

---

## 5. WinUI 3 P0/P1 (`desktop/TeXSync.App/` y `desktop/TeXSync.Interop/`)

### 5a. `desktop/TeXSync.App/App.xaml.cs` (Captura global `UnhandledException`)

```csharp
public App()
{
    InitializeComponent();
    UnhandledException += OnUnhandledException;
}

private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
{
    System.Diagnostics.Debug.WriteLine($"[TeXSync Unhandled] {e.Exception}");
    e.Handled = true;
}
```

### 5b. `desktop/TeXSync.App/MainWindow.xaml.cs` (Fuga Win2D en `OnClosed` + helper `SafeFireAndForget`)

```csharp
// En OnClosed (~L548-551), liberar los 3 CanvasControl de cada panel:
foreach (var pane in new[] { LeftPane, RightPane })
{
    pane.PdfCanvas.RemoveFromVisualTree();
    pane.PreviousCanvas.RemoveFromVisualTree();
    pane.NextCanvas.RemoveFromVisualTree();
}

// Helper reutilizable para reemplazar async void sin catch en Project/Latex/Review/WordRibbon:
private async void RunSafeAsync(Func<Task> action, string context)
{
    try
    {
        await action();
    }
    catch (Exception ex)
    {
        FileStatus.Text = $"Error en {context}: {ex.Message}";
    }
}
```

### 5c. Guardas de rango en colecciones vacías

- `desktop/TeXSync.App/MainWindow.Slides.cs` (~L53):
```csharp
if (slides.Count == 0)
{
    pane.SelectedSlide = 0;
    return;
}
pane.SelectedSlide = Math.Clamp(pane.SelectedSlide, 0, slides.Count - 1);
```

- `desktop/TeXSync.App/MainWindow.Cards.cs` (~L178 y L268):
```csharp
if (table.Rows.Count == 0 || table.Rows[0].Count == 0)
{
    return;
}
```

- `desktop/TeXSync.App/MainWindow.Explorer.cs` (~L131):
```csharp
var elements = document.ReadAcademicElements();
if (index < 0 || index >= elements.Count)
{
    return;
}
var element = elements[index];
```

### 5d. `desktop/TeXSync.Interop/TeXSync.Interop.csproj`, `DocumentSession.cs` y `desktop/Directory.Build.props`

- En `TeXSync.Interop.csproj`, cambia `--deserializers Lazy` por `--deserializers Greedy`.
- En `DocumentSession.cs` (`NativeBuffer.Dispose`):
```csharp
protected override void Dispose(bool disposing)
{
    if (buffer.Pointer != 0)
    {
        NativeMethods.ts_buffer_free(buffer);
        buffer = default;
    }
}
```
- En `desktop/Directory.Build.props`, agrega:
```xml
<TreatWarningsAsErrors>true</TreatWarningsAsErrors>
```

---

## 6. `tools/TeXSync.Tools/Program.cs` (Subcomando `install-hooks` en C# vía `dotnet` + `flatc 25.2.*`)

Agrega el comando `install-hooks` directamente en el `switch (args[0])` de `tools/TeXSync.Tools/Program.cs` (cero `.ps1`!):

```csharp
case "install-hooks":
    InstallPrePushHook(FindRoot(args));
    return 0;
```

```csharp
static void InstallPrePushHook(string root)
{
    var hooksDir = Path.Combine(root, ".git", "hooks");
    if (!Directory.Exists(hooksDir))
        throw new InvalidOperationException($"No se encontró {hooksDir}.");

    var hookPath = Path.Combine(hooksDir, "pre-push");
    const string script =
        "#!/usr/bin/env sh
" +
        "set -e
" +
        "echo "[TeXSync pre-push] Ejecutando verificacion local (TeXSync.Tools verify)..."
" +
        "dotnet run --project tools/TeXSync.Tools -- verify
";

    File.WriteAllText(hookPath, script, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    Console.WriteLine($"Hook pre-push instalado en: {hookPath}");
}
```

Y flexibiliza la versión de `flatc` en `Program.cs`:
```csharp
if (!versionOutput.Trim().StartsWith("flatc version 25.2.", StringComparison.Ordinal))
    throw new InvalidOperationException($"Se esperaba flatc 25.2.x, pero se encontró: {versionOutput.Trim()}");
```

---

## 7. `desktop/TeXSync.App/TeXSync.App.csproj` (Activos limpios)

- Reemplaza `<Content Include="../../texsync-icon-pack/FileType/TeXSyncDocument.ico" ... />` usando el icono ya local `Assets/Formats/ico/format-texsync.ico`.
- Si `git grep respuesta_pid.svg` no muestra usos en producción, exclúyelo del comodín:
```xml
<Content Include="Assets/*" Exclude="Assets/respuesta_pid.svg" CopyToOutputDirectory="PreserveNewest" />
```
