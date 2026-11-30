# ADR-0001 — Contrato binario FFI v1

**Estado** · Aceptado en Día 0.

## Contexto

La ventana WinUI 3 necesita enviar comandos y dibujar los resultados del núcleo Rust. La representación intermedia en Rust conserva la autoridad sobre el estado documental.

## Decisión

`texsync-ffi` expone una ABI `extern "C"`. `TeXSync.Interop` la consume mediante P/Invoke. El núcleo identifica cada documento mediante un handle opaco `TsDocHandle*`. Los mensajes del protocolo usan FlatBuffers y los resultados de exportación contienen los bytes del formato solicitado.

La superficie mínima comprende `ts_doc_new`, `ts_doc_dispatch`, `ts_doc_render`, `ts_doc_export`, `ts_buffer_free` y `ts_doc_free`. Las firmas y responsabilidades se documentan en la sección «Contrato Binario Inicial FFI v1» de la [especificación técnica](../architecture/TeXSync_Arquitectura.tex).

## Consecuencias

Los búferes de salida se transfieren como `TsByteSlice { ptr, len }` y pueden leerse mientras están vigentes. Rust libera sus búferes y documentos mediante `ts_buffer_free` y `ts_doc_free`. Las operaciones que devuelven estado usan `TsResultCode`. Los pánicos de Rust se contienen en la frontera nativa.

Las pruebas de contrato deben verificar la interoperabilidad de los mensajes y los ciclos de vida de handles y búferes.

## Primer lote de Fase 1

El [esquema canónico](../../core/crates/texsync-ffi/schema/contract.fbs) usa el identificador `TSV1`. `ts_doc_dispatch` recibe bytes de un `EditCommand` y devuelve un `ChangeEvent` con la revisión. `ts_doc_render` recibe un puntero a un `TsByteSlice` de entrada que contiene un `Viewport` y devuelve un `DisplayList` para Win2D. El ancho del viewport y la geometría de salida se expresan en píxeles independientes del dispositivo.

Los punteros de entrada se prestan durante la llamada. El llamante aporta el almacenamiento de la estructura de salida. El núcleo rellena el puntero y el tamaño del búfer cuando tiene éxito y deja la salida vacía al devolver un error. Interop serializa las llamadas por documento. Los comandos y viewports comparten la serialización mediante `ArrayPool<byte>`. Solo se prestan los bytes escritos y el búfer se limpia al devolverlo.

FlatSharp usa el lector `Greedy` para materializar la respuesta desde la memoria nativa antes de liberarla. WinUI consume tipos administrados de Interop con datos propios. Los códigos de error de Rust se exponen como `TeXSyncNativeException.ResultCode`. La excepción deriva de `InvalidOperationException` y conserva los mensajes existentes. Los diagnósticos que llegan en una respuesta válida siguen usando `InvalidOperationException`. El modo de lectura cambia en C# y conserva la representación binaria `TSV1` y las firmas nativas.

### Concurrencia y vida del handle

`ts_doc_dispatch`, `ts_doc_render` y `ts_doc_export` pueden invocarse desde varios hilos sobre el mismo handle. Rust serializa estas operaciones por documento con un único mutex que protege la IR y su caché PDF. Cada resultado se construye con una sola revisión. Si un pánico deja el mutex envenenado, las llamadas válidas posteriores al mismo handle devuelven `InternalError` con la salida vacía.

El llamante mantiene vivo el handle hasta que terminen todas las llamadas, incluidas las que esperan el mutex, y después llama una sola vez a `ts_doc_free`. Las llamadas concurrentes necesitan almacenamiento de salida independiente. Cada búfer devuelto puede sobrevivir al handle y se libera una sola vez con `ts_buffer_free` después de su último uso. Interop conserva su bloqueo de sesión para coordinar las llamadas con `Dispose`. Las firmas, el esquema y los códigos del ABI v1 se conservan.

`TsResultCode` define `Ok = 0`, `InvalidArg = 1`, `InternalError = 2` y `NotImplemented = 3`. `ts_doc_new` devuelve un puntero nulo si la creación falla con un pánico recuperable. `ts_doc_export` reserva su firma ABI y devuelve `NotImplemented` hasta incorporar los adaptadores.

## Extensión del protocolo para Word

`ts_doc_dispatch` admite dos comandos adicionales. `ImportDocument` recibe la ruta absoluta al `.docx` y devuelve `ChangeEvent.imported_text` con el texto de la IR. `SaveDocument` recibe la ruta absoluta y el formato, y devuelve la revisión vigente después de escribir el archivo. WinUI elige las rutas mediante los selectores de Windows. Rust realiza la lectura y escritura, y `texsync-io` consume `texsync-ir` para generar la salida. El guardado escribe un archivo temporal en el directorio de destino y lo sustituye al completar la escritura.

`ts_doc_export` devuelve los bytes del paquete Word para `DocumentFormat.Docx = 1`. Los formatos sin adaptador conservan `NotImplemented`. Se añaden `IoError = 4` para fallos de acceso y `InvalidDocument = 5` para entradas incompatibles o contenido fuera de los límites del adaptador. Estos cambios conservan los símbolos ABI, los discriminantes previos y el identificador `TSV1`.

El mismo comando `ImportDocument` admite rutas absolutas a `.pptx`. `texsync-io` sigue la lista de diapositivas definida por la presentación y proyecta su texto sobre la IR. Esta proyección conserva el orden mediante separadores de texto. Las diapositivas y sus objetos siguen siendo parte del archivo original. El contrato binario de importación continúa siendo el mismo.

`DocumentFormat.Pptx = 2` habilita `SaveDocument` y `ts_doc_export` para PowerPoint. El adaptador genera diapositivas 16:9 con cuadros de texto editables. Dos saltos de línea consecutivos separan diapositivas. El guardado comprueba que la extensión coincida con el formato y comparte el reemplazo atómico con Word.

## Vista previa y salida PDF

`Viewport.paginated` activa la vista A4 con un número de página de base cero. `DisplayList.pdf_page` devuelve el tamaño, las líneas, sus coordenadas en puntos PDF y el número total de páginas. FFI reutiliza la maquetación de la revisión actual para la vista previa, las consultas de posición y la exportación.

`HitTestPdf` consulta una posición de página y devuelve un `PdfHit`. Un acierto incluye los límites UTF-8 de la línea en la IR y su texto original. `ReplaceText` modifica un rango de la revisión indicada. Los comandos con una revisión anterior devuelven `StaleRevision = 7`. `ChangeEvent.document_text` conserva el campo binario que antes se llamaba `imported_text` y ahora devuelve tanto texto importado como editado.

`DocumentFormat.Pdf = 3` habilita `SaveDocument` y `ts_doc_export` para PDF. `texsync-layout` usa HarfRust y la fuente instalada que obtiene de `texsync-pkg`. FFI adapta las páginas y los glifos a `texsync-io`, que escribe el PDF con la fuente incrustada como subconjunto. El código `UnsupportedGlyph = 6` indica que un carácter carece de glifo en la fuente disponible. La importación de PDFs externos queda fuera de este contrato.
