# ADR-0017 — Compilación LaTeX y recursos vinculados

La compilación reconoce las directivas de cabecera de pdfLaTeX, XeLaTeX y LuaLaTeX. LuaLaTeX requiere que el usuario lo habilite durante la sesión del documento. La selección queda en memoria y se reinicia al cambiar de proyecto. Los motores conservan la ejecución de comandos externos deshabilitada. LuaLaTeX también se ejecuta con acceso a sockets deshabilitado.

El árbol auxiliar de paquetes se encuentra en `%LOCALAPPDATA%/TeXSync/latex/texmf`. Para instalaciones externas compatibles de TeX Live, TeXSync usa el gestor en modo usuario con ese árbol. El paquete se limita al catálogo y la instalación requiere una acción del usuario. Una instalación administrada mantiene su propio gestor, como establece el ADR-0016.

La vista automática usa una pasada y conserva el último PDF correcto mientras compila. El botón Compilar y la exportación hacen una segunda pasada cuando hay referencias cruzadas. Para imágenes ausentes con rutas literales conocidas puede mostrar marcadores y señalar los recursos faltantes. La exportación exige los recursos reales. Las referencias parametrizadas pueden resolver imágenes del mismo directorio bajo la carpeta de recursos elegida. La vinculación de una carpeta desde la vista se conserva durante la sesión.

El contrato binario v1 añade `allow_lua` y `fast_preview` a `CompileLatex`, `needs_lua_consent` a `CompiledLatex`, `can_install_packages` a `LatexEngineResult` y `figure_alignment` a `AcademicEntry`. Los campos son aditivos y conservan los valores predeterminados anteriores.
