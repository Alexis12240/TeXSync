# AGENTS.md — Reglas de Arquitectura y Gobernanza de Ingeniería de TeXSync

Este archivo define las normas vinculantes de arquitectura, límites de módulos y flujo de ejecución para desarrolladores humanos y agentes de IA que trabajen en el repositorio de **TeXSync**.

## 1. Visión y Principio Rector (Día 0)

**TeXSync** es una aplicación nativa de Windows de edición documental WYSIWYG con núcleo en **Rust** e interfaz en **C# .NET 10**. La fase 2 abarca proyectos locales, intercambio de Word y PowerPoint, edición en la vista previa PDF de TeXSync, exportación a PDF y descarga progresiva de paquetes. La fase 3 prevé colaboración P2P gratuita mediante **WebRTC y CRDTs** con un registro offline. El intercambio de deltas ya se prueba en memoria. El transporte WebRTC, la presencia y el registro SQLite se difieren mientras se consolidan los visores locales.

El código base debe mantenerse permanentemente como un sistema ordenado, modular y con dependencias estrictamente unidireccionales (**matriz de diseño triangular inferior**), apto para el desarrollo paralelo de múltiples agentes sin regresiones ni código duplicado.

## 2. Matriz de Diseño Axiomático (MIT) — Dependencias Permitidas

Ningún cambio puede introducir dependencias por encima de la diagonal (dependencias circulares o filtraciones entre capas):

| Requisito Funcional (FR) | `texsync-ir` | `texsync-sync` | `texsync-pkg` | `texsync-layout` | `texsync-io` | `texsync-ffi` | `TeXSync.UI` (WinUI 3) | 
| ----- | ----- | ----- | ----- | ----- | ----- | ----- | ----- | 
| **FR1:** Modelo documental único y convergente | **X** | · | · | · | · | · | · | 
| **FR2:** Sincronización P2P y log offline | X | **X** | · | · | · | · | · | 
| **FR3:** Descarga progresiva de paquetes/fuentes | · | · | **X** | · | · | · | · | 
| **FR4:** Maquetación incremental y *hit-testing* | X | · | X | **X** | · | · | · | 
| **FR5:** Transpilación `.docx`, `.pptx`, `.pdf`, EPUB | X | · | X | · | **X** | · | · | 
| **FR6:** Puente binario FFI Rust $\leftrightarrow$ C# | X | X | · | X | X | **X** | · | 
| **FR7:** Interfaz WYSIWYG, cursores y comentarios | · | · | · | · | · | X | **X** | 

### Reglas estrictas de frontera

1. **`texsync-ir` no depende de ningún otro crate interno.** Jamás debe contener etiquetas crudas de OOXML (`.docx`/`.pptx`), sintaxis LaTeX ni detalles de UI o red.

2. **`texsync-pkg` es completamente independiente (diagonal).** Solo gestiona caché local, verificación criptográfica y descarga bajo demanda de fuentes/paquetes.

3. **`texsync-io` y `texsync-layout` consumen `texsync-ir` y `texsync-pkg`, nunca entre sí.**

4. **`TeXSync.App` solo se comunica con el núcleo mediante `TeXSync.Interop` y `texsync-ffi`.** Está prohibido que C# mantenga una copia mutable paralela del documento, resuelva conflictos CRDT o manipule archivos `.docx`/SQLite directamente.


## 2.1 Decisiones Arquitectónicas Cerradas (Día 0)

- **Framework de UI**. **WinUI 3 (Windows App SDK sobre .NET 10)** con renderizado Win2D/Direct2D.
- **Contrato Binario FFI v1 (`texsync-ffi`):** ABI `extern "C"` con handles opacos (`TsDocHandle*`), `TsByteSlice { ptr, len }`, códigos `TsResultCode` (sin cruzar `panic!`), serialización **FlatBuffers** y símbolos mínimos `ts_doc_new`, `ts_doc_dispatch`, `ts_doc_render`, `ts_doc_export`, `ts_buffer_free` y `ts_doc_free`.
- **Alcance de PDF en Fase 2:** Edición directa en vivo sobre la vista previa PDF de proyectos TeXSync (vía *hit-testing* sobre `texsync-ir`) y exportación fiel a `.pdf`. La importación/exportación bidireccional de archivos externos en Fase 2 aplica a **Word (`.docx`)** y **PowerPoint (`.pptx`)**; importar archivos `.pdf` externos arbitrarios queda explícitamente fuera de Fase 2.

## 3. Estructura Canónica del Repositorio

```
texsync/
├── AGENTS.md                        # Este documento (reglas vinculantes)
├── docs/
│   ├── architecture/
│   │   └── TeXSync_Arquitectura.tex # Especificación técnica maestra
│   └── adr/                         # Registro de Decisiones de Arquitectura (ADR-0001.md...)
├── core/                            # Workspace de Rust (compila a texsync_core.dll)
│   ├── Cargo.toml
│   └── crates/
│       ├── texsync-ir/              # AST semántico, IDs CRDT, citas y comentarios anclados
│       ├── texsync-sync/            # Intercambio y validación de deltas CRDT
│       ├── texsync-pkg/             # Cargador progresivo de paquetes, fuentes y caché local
│       ├── texsync-layout/          # Maquetación incremental, display lists e índice hit-testing
│       ├── texsync-io/              # DOCX/PPTX, salida PDF, LaTeX y proyectos locales
│       └── texsync-ffi/             # ABI extern "C", FlatBuffers y propiedad de búferes
├── desktop/                         # Solución C# .NET 10 con WinUI 3
│   ├── TeXSync.sln
│   ├── TeXSync.Interop/             # Envoltorio mínimo P/Invoke + destructores seguros FFI
│   ├── TeXSync.App/                 # Editor WYSIWYG, vistas, proyectos y recursos WinUI
│   └── TeXSync.ArchTests/           # Pruebas de arquitectura (NetArchTest) y contratos
├── tools/
│   └── TeXSync.Tools/               # Verificación local, generación del protocolo e instalación del hook
└── texsync-icon-pack/               # Recursos gráficos de referencia y guía de uso

```

## 4. Las 7 Propiedades de Ingeniería Obligatorias

1. **Fuente única de verdad:** Toda regla de negocio, estado documental, cita bibliográfica y comentario tiene autoridad exclusiva en `texsync-ir`.

2. **Implementación canónica:** Un solo formato de serialización FFI, un solo motor de estilos y una sola ruta por responsabilidad. Prohibido dejar implementaciones paralelas o capas de compatibilidad sin llamantes reales.

3. **Módulos profundos (John Ousterhout):** Cada *crate* encapsula su complejidad interna y expone la interfaz pública más pequeña y estable posible (`pub(crate)` por defecto).

4. **Alta cohesión, bajo acoplamiento:** Respetar el grafo acíclico de la Sección 2. Prohibido el estado mutable global compartido.

5. **Localidad del cambio:** Un cambio en un concepto del dominio debe resolverse en un único lugar lógico, apoyado en `match` exhaustivo en Rust (sin comodines `_` que oculten variantes nuevas).

6. **Eliminar antes que acumular:** Al reemplazar una implementación, migrar a todos los llamantes y eliminar el código obsoleto dentro del mismo lote de cambios.

7. **Arquitectura aplicable por máquina.** Toda regla arquitectónica relevante debe respaldarse con tipos, linters o pruebas que se ejecuten en la verificación local.

### Prueba de eliminación para nuevas abstracciones

Antes de crear un nuevo *trait*, capa o archivo envolvente, responder:

> *Si elimino esta capa, ¿la complejidad desaparece o se dispersa entre los llamantes?*
> Solo se conservan abstracciones que encapsulan complejidad real.

## 5. Verificación automatizada local obligatoria

Todo commit o pull request debe superar `dotnet run --project tools/TeXSync.Tools -- verify` desde la raíz. La herramienta valida la matriz de dependencias y compara el código Rust generado con `flatc` 25.2.10. Después ejecuta las comprobaciones de ambos entornos.

| Entorno | Comprobaciones |
| --- | --- |
| Rust (`core/`) | `cargo check --locked --workspace --all-targets`, `cargo test --locked --workspace`, `cargo clippy --locked --workspace --all-targets -- -D warnings`, `cargo fmt --all -- --check` y `cargo-deny --locked check`. Las pruebas cubren convergencia CRDT y contratos del ABI. |
| .NET (`desktop/`) | `dotnet build --configuration Release /warnaserror` y `dotnet test --configuration Release --no-build`. `TeXSync.ArchTests` comprueba que la UI mantenga sus límites de persistencia, red e interoperabilidad. |

El comando `dotnet run --project tools/TeXSync.Tools -- install-hooks` instala la comprobación local previa a cada push. Consulta el README para configurar las rutas de las herramientas.

## 6. Protocolo de Ejecución para Agentes y Desarrollo Paralelo

1. **Aislamiento en Git worktree:** Cada tarea o lote de refactorización se ejecuta en un `git worktree` dedicado y en una rama independiente.

2. **Lotes completos y atómicos:** Prohibido introducir abstracciones nuevas sin migrar a los llamantes y borrar la implementación sustituida en el mismo ciclo.

3. **Registro de Decisiones (ADR):** Todo cambio de contrato FFI, formato de almacenamiento local o límite entre *crates* requiere crear o actualizar un ADR en `docs/adr/ADR-XXXX.md`.

4. **Escalamiento limpio:** Si surge una decisión de producto, cambio disruptivo de formato o modificación de la matriz de la Sección 2, registrarla como pendiente de confirmación antes de aplicarla y continuar con tareas independientes.

5. **Anti-patrones prohibidos:**

   * Sobre-abstraer o crear directorios sin complejidad real que encapsular.

   * Sacrificar legibilidad para reducir líneas de código.

   * Fusionar conceptos de distinto significado solo por uniformidad estética.
