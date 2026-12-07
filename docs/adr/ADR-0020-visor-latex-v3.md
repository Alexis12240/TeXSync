<!-- SPDX-License-Identifier: Apache-2.0 -->
# ADR-0020 — Visor LaTeX de TeXSync v3

El esquema canónico TSV1 añade los mensajes SyncLatex, FormatLatex y
CompleteLatex y sus respuestas al final de la unión existente. Los campos
adicionales de CompiledLatex y CompileLatex son opcionales. Los símbolos
texsync_ir_sync_from_latex, texsync_ir_format_latex y texsync_ir_complete
usan el mismo despacho, manejador opaco y contrato de búfer que
ts_doc_dispatch. texsync_buffer_free y ts_buffer_free comparten el liberador.
El cliente WinUI puede seguir usando el despachador genérico.

El modelo semántico de símbolos, los rangos UTF-8 y el control de revisiones
viven en texsync-ir. El adaptador texsync-io interpreta las construcciones
LaTeX y limita la lectura de archivos a dependencias literales bajo la
carpeta del proyecto. El motor TeX resuelve la expansión de macros y
el comportamiento particular de las clases durante la compilación.
La proyección editable hacia la IR reutiliza ApplyLatex y valida la
revisión nativa antes de modificar el documento.

La interfaz mantiene un RichEditBox por panel. Convierte los rangos UTF-8 a
UTF-16 antes de editarlos o dibujarlos. El resaltado cruzado reutiliza
LocateSource y las posiciones de SyncTeX. El evento de visualización
actualiza Win2D y el desplazamiento. Los cambios de fuente siguen usando
el coordinador anti-eco compartido de la Fase 0.
