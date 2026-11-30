# ADR-0017 — Compilación LaTeX y recursos vinculados

**Estado** · Aceptado e implementado en Fase 2.

La compilación reconoce las directivas de cabecera de pdfLaTeX, XeLaTeX y LuaLaTeX. LuaLaTeX requiere que el usuario lo habilite durante la sesión del documento. La selección queda en memoria y se reinicia al cambiar de proyecto. Los motores conservan la ejecución de comandos externos deshabilitada. LuaLaTeX también se ejecuta con acceso a sockets deshabilitado.

El árbol auxiliar de paquetes se encuentra en `%LOCALAPPDATA%/TeXSync/latex/texmf`. Para instalaciones externas compatibles de TeX Live, TeXSync usa el gestor en modo usuario con ese árbol. Si falta un paquete reconocido del catálogo, TeXSync lo prepara automáticamente y reintenta la compilación. Si la preparación falla, conserva el diagnóstico y permite reintentar manualmente. Una instalación administrada mantiene su propio gestor, como establece el ADR-0016.

La vista automática usa una pasada y conserva el último PDF correcto mientras compila. El botón Compilar y la exportación hacen una segunda pasada cuando hay referencias cruzadas. La vista puede mostrarse con marcadores para las imágenes faltantes. Esto incluye rutas literales que se pasan como argumentos a macros que llaman a `\includegraphics`. La exportación exige los recursos reales. Las referencias parametrizadas pueden resolver imágenes del mismo directorio bajo la carpeta de recursos elegida. La vinculación de una carpeta desde la vista se conserva durante la sesión.

El contrato binario v1 añade `allow_lua` y `fast_preview` a `CompileLatex`, `needs_lua_consent` a `CompiledLatex`, `can_install_packages` a `LatexEngineResult` y `figure_alignment` a `AcademicEntry`. Los campos son aditivos y conservan los valores predeterminados anteriores.

La alineación y el anclaje son propiedades distintas de una figura. Para cambiar el anclaje, el ABI conserva `MoveFigure` por coordenadas de página y `ReanchorFigure` por desplazamiento UTF-8. [ADR-0018](ADR-0018-edicion-de-hoja-y-reubicacion.md)
