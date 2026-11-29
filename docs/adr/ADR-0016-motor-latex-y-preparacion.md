# ADR-0016 — Preparación del motor LaTeX

## Estado

Aceptado para la fase 2.

## Decisión

El launcher consulta si existe un motor local. La edición y la vista previa del modelo documental quedan disponibles mientras se prepara el motor de compilación de fuentes LaTeX completas. Se reutilizan las instalaciones detectadas y la descarga requiere una acción del usuario.

El motor administrado usa TinyTeX-1 para Windows v2026.11. El crate `texsync-pkg` prepara la distribución en una carpeta temporal, verifica su SHA-256 y prueba el ejecutable antes de activar la instalación en `%LOCALAPPDATA%/TeXSync/latex/TinyTeX`. La preparación no requiere privilegios de administrador. La ruta del sistema y las demás instalaciones permanecen intactas.

Cuando la compilación identifica un archivo faltante del catálogo de TeXSync, se puede agregar el paquete correspondiente mediante el gestor de la distribución administrada. Su repositorio está predefinido y el proyecto no puede proporcionar nombres de paquetes arbitrarios ni URLs. Las instalaciones existentes se mantienen con su propio gestor.

El contrato binario v1 agrega las variantes `ManageLatexEngine` y `LatexEngineResult` al final de sus uniones. `CompiledLatex` agrega el campo opcional `package_file`. Las firmas C y la numeración de las variantes previas se conservan. La interfaz invoca las operaciones alojadas en Rust por FFI.
