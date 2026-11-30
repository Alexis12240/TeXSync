<!-- SPDX-License-Identifier: Apache-2.0 -->
# ADR-0019 — Preferencias y staging de proyectos

Los servicios de escritorio se compilan en TeXSync.Interop. WinUI solo recibe
preferencias y proyecciones. Rust conserva el documento y la lectura y escritura
de proyectos.

Los proyectos nuevos usan el marcador binario .texsync-workspace. Rust reconoce
el antiguo archivo .texsync y lo renombra en el siguiente guardado. El snapshot
proyecto.tsync conserva su formato. El directorio .texsync puede contener
project.json y staging/assets. Las versiones anteriores pueden abrir un snapshot que solo contenga nodos
admitidos por su versión al seleccionar directamente proyecto.tsync.

Las preferencias globales se guardan en %APPDATA%/TeXSync/settings.json. Un
proyecto puede sobreescribir propiedades individuales en .texsync/project.json.
La autorización global de LuaLaTeX no se toma del archivo del proyecto. Las
fuentes que piden LuaLaTeX siguen sujetas a la autorización de la sesión.

La preparación de TinyTeX y el gestor tlmgr de la interfaz usan un servicio C#.
La compilación sigue pasando por el ABI v1. CompileLatex agrega tres campos
opcionales al final para el motor por omisión, la captura de SyncTeX y la
autorización del motor por omisión. Las directivas del documento conservan
precedencia y el permiso Lua de sesión se mantiene separado.

InsertAcademic admite campos opcionales al final para el nombre de figura,
ancho, alineación y colocación. Rust registra el formato semántico en el IR;
los nodos anteriores conservan su proyección histórica. Los proyectos con
fuente LaTeX completa referencian el activo de .texsync/staging/assets, y
los documentos nativos lo incrustan en el snapshot.
