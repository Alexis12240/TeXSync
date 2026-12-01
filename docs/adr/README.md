# Registro de decisiones de arquitectura de TeXSync

Registra aquí las decisiones sobre contratos FFI, límites entre *crates*, almacenamiento local y protocolo P2P. Usa el formato `ADR-XXXX-titulo.md` y enlaza las decisiones que amplíen o sustituyan una anterior.

| ADR | Estado | Decisión |
| --- | --- | --- |
| [0001](ADR-0001-contrato-binario-ffi-v1.md) | Vigente | ABI C v1, mensajes FlatBuffers con identificador `TSV1`, concurrencia por handle y propiedad de los búferes. |
| [0002](ADR-0002-convergencia-de-texto.md) | Implementado en memoria | Convergencia de réplicas Automerge y validación de deltas. WebRTC y SQLite quedan diferidos. |
| [0003](ADR-0003-contenido-academico.md) | Ampliado | Figuras, ecuaciones y citas ancladas al cuerpo del documento. |
| [0004](ADR-0004-proyectos-y-edicion-latex.md) | Ampliado por 0012 | Instantánea `.tsync` y edición de la proyección con `ApplyLatex`. |
| [0005](ADR-0005-edicion-de-diapositivas.md) | Ampliado por 0014 y 0018 | Proyección y edición de texto de diapositivas. |
| [0006](ADR-0006-figuras-en-pdf.md) | Ampliado por 0010 y 0011 | Maquetación y salida PDF de figuras PNG y JPEG. |
| [0007](ADR-0007-archivos-latex-y-anclas-del-esquema.md) | Sustituido en parte por 0008 | Los anclajes y las rutas LaTeX siguen vigentes. RichEditBox sustituyó a Monaco como editor. |
| [0008](ADR-0008-editor-nativo-y-revision-latex.md) | Vigente | Editor nativo con RichEditBox y revisión local de LaTeX. |
| [0009](ADR-0009-anclas-de-figuras-desde-word-y-latex.md) | Ampliado por 0018 | `MoveFigure` traduce coordenadas de página a un ancla. También se pueden mover bloques de figura desde LaTeX. |
| [0010](ADR-0010-edicion-directa-y-formulas-en-vistas.md) | Ampliado por 0011, 0014 y 0018 | Edición directa sobre una revisión del documento y salida de fórmulas a Word y PDF. |
| [0011](ADR-0011-formulas-compuestas-y-edicion-en-vivo.md) | Vigente | Fórmulas compuestas en la IR y proyección a las vistas y exportadores. |
| [0012](ADR-0012-carpetas-de-proyecto-y-vistas-enriquecidas.md) | Ampliado por 0019 | Carpetas con marcador `.texsync`, instantánea, fuente LaTeX y figuras. |
| [0013](ADR-0013-inicio-y-compilacion-de-fuentes-completas.md) | Ampliado por 0016 y 0017 | Inicio nativo, proyectos recientes y compilación de fuentes LaTeX completas. |
| [0014](ADR-0014-contenido-de-office-y-tablas.md) | Ampliado por 0018 | Importación del contenido admitido de Office, tablas en la IR y edición de celdas. |
| [0015](ADR-0015-seleccion-y-edicion-entre-vistas.md) | Vigente | Selección entre vistas, edición de líneas LaTeX, SyncTeX y alineación de figuras. |
| [0016](ADR-0016-motor-latex-y-preparacion.md) | Ampliado por 0019 | Preparación de TinyTeX-1 para Windows a partir del ejecutable autoextraíble verificado con SHA-256. |
| [0017](ADR-0017-compilacion-latex-y-recursos-vinculados.md) | Vigente | Selección de motor, recursos vinculados, paquetes auxiliares y vista rápida LaTeX. |
| [0018](ADR-0018-edicion-de-hoja-y-reubicacion.md) | Vigente | Edición sobre la hoja, `ReanchorFigure` por desplazamiento UTF-8 y soporte de figuras y tablas en el adaptador PowerPoint. |
| [0019](ADR-0019-preferencias-y-staging-v3.md) | Vigente | Preferencias de usuario y proyecto, staging de activos y ampliaciones compatibles del ABI v1. |
| [0020](ADR-0020-visor-latex-v3.md) | Vigente | Contrato TSV1 del visor LaTeX y separación entre IR, adaptador de sintaxis y editor nativo. |
| [0021](ADR-0021-visor-pdf-v3.md) | Vigente | Contrato SyncTeX v1 e intercambio del PDF compilado en memoria. |
| [0022](ADR-0022-visor-word-y-bibliografia.md) | Vigente | Mutaciones de Word, recorte reversible, agrupación y biblioteca de citas en TSV1. |
| [0023](ADR-0023-prototipo-superficie-win32.md) | Evaluación | Ventana Win32 con edición en la hoja, cinta adaptable y catálogo Material. Consulta el [estado y pendientes](../design/ESTADO_PROTOTIPO_WIN32.md). |
