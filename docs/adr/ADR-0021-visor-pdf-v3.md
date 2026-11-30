<!-- SPDX-License-Identifier: Apache-2.0 -->
# ADR-0021 — Visor PDF y sincronización de la compilación LaTeX

**Estado:** Vigente.

## Decisión

El adaptador LaTeX de `texsync-io` lee SyncTeX plano o gzip. Indexa las cajas por entrada y línea y por franjas verticales de página. `texsync-ir` conserva la autoridad sobre las anclas CRDT. El adaptador interpreta la sintaxis LaTeX y las coordenadas de maquetación.

Se amplía el contrato de [ADR-0001](ADR-0001-contrato-binario-ffi-v1.md) con `ForwardSyncResponse`, `ReverseSyncResponse`, `PdfRectPt` y `SourceSpan`. Las páginas empiezan en uno. Las coordenadas están en puntos PDF desde la esquina superior izquierda. Los desplazamientos del fuente están en bytes UTF-8. Los nuevos miembros de la unión se agregan al final para conservar los discriminantes del ABI v1.

`texsync_synctex_load` copia las entradas necesarias para una compilación y entrega un handle opaco e inmutable. `texsync_synctex_unload` libera el índice. `texsync_synctex_forward` y `texsync_synctex_reverse` devuelven el `Message` TSV1 habitual. Sus búferes se liberan con `ts_buffer_free`. .NET posee el handle con `SafeHandle`. Para incluir un intervalo semántico, el índice necesita el texto de la entrada seleccionada. Los IDs de la IR se devuelven cuando existe un ancla en la proyección semántica.

El visor mantiene una instantánea de PDF e índice SyncTeX por compilación. El PDF se carga desde memoria. Win2D prepara el raster visible antes del intercambio y el panel conserva la página y el desplazamiento vertical relativo. La navegación entre paneles lleva la revisión y el origen para descartar realimentación.
