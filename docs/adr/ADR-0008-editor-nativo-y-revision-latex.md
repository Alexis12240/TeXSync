# ADR-0008 · Editor nativo y revisión local de LaTeX

**Estado** · Aceptado. Sustituye la decisión de superficie de código del ADR-0007.

La superficie WinUI vuelve a usar `RichEditBox` con comandos y presentación de TeXSync. El editor mantiene el borrador de la proyección LaTeX y usa `ApplyLatex` para validarlo contra la revisión Rust. Los recursos y el puente WebView2 de Monaco se retiran.

`ReviewLatex` y `LatexReviewReport` se añaden al final de la unión FlatBuffers v1. El primero recibe una captura del código, el revisor y sus opciones. El segundo devuelve avisos ordenados, con línea y columna a partir de uno cuando la herramienta puede localizarlos, o un error de ejecución. Los símbolos existentes y el formato `.tsync` se conservan. Interop usa una sesión dedicada para la consulta y evita bloquear las operaciones del documento abierto.

`texsync-io` ejecuta ChkTeX o Java con el JAR TeXtidote elegido por el usuario. Se usan argumentos fijos, un directorio temporal y límites de tiempo y salida. Las rutas se eligen desde la ventana de revisión. La revisión es local y solo abarca el archivo principal. No modifica el documento. TeXtidote permite español e inglés.
