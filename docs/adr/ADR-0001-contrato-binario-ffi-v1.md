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
