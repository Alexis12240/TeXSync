# Política de Seguridad de TeXSync

## Reporte de vulnerabilidades

Si descubres una vulnerabilidad de seguridad en **TeXSync** (por ejemplo, ejecución arbitraria de comandos vía LaTeX, *path traversal* en archivos `.tsync`/`.docx`/`.pptx`/`.zip`, fallos de memoria en la frontera FFI o descarga insegura de paquetes), por favor **no abras un issue público**.

Repórtala de forma privada a través de cualquiera de estos dos canales:

- **GitHub Security Advisories:** sección *Security -> Report a vulnerability* del repositorio `Alexis12240/TeXSync`.
- **Correo directo del mantenedor:** `alexisuag@gmail.com` (asunto: `[SECURITY] TeXSync - <resumen breve>`).

Incluye pasos mínimos de reproducción, versión/commit afectado y archivo de prueba (si aplica). Recibirás acuse de recibo en un plazo objetivo de 72 horas.

## Fronteras de seguridad vigentes

- **Compilación LaTeX aislada (`texsync-io`):** invocación restringida a `pdflatex`, `xelatex` y `lualatex` con `-no-shell-escape`, `-no-parse-first-line`, `openin_any=p`, `openout_any=p`, timeout de 45 s y consentimiento explícito + `--nosocket` para LuaLaTeX.
- **Archivos Office y proyectos (`texsync-io`):** límites estrictos de descompresión (128 MiB por paquete, 16 MiB por XML), rechazo de escapes `..` y `TargetMode` externos, y validación de symlinks.
- **Descarga de paquetes (`texsync-pkg`):** lista blanca de paquetes permitidos, verificación SHA-256 y extracción ZIP validada contra *path traversal*.
- **Frontera FFI (`texsync-ffi` / `TeXSync.Interop`):** `unsafe_op_in_unsafe_fn = "deny"`, contención de `panic!` en la frontera `extern "C"` y sincronización interna sobre `TsDocHandle`.
