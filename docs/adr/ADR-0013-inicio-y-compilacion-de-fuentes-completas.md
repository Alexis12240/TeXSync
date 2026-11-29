# ADR-0013 — Inicio y compilación de fuentes completas

## Estado

Aceptado para la fase 2.

## Decisión

El inicio nativo abre proyectos, plantillas y archivos de Office. Rust guarda el índice local de proyectos abiertos y sus resúmenes. Los datos del HTML v5 son una referencia visual y el inicio muestra los proyectos reales del equipo.

Los documentos compatibles siguen usando la proyección del IR. Cuando se abre una fuente LaTeX completa o la edición rebasa esa proyección, el editor conserva la fuente y ofrece un PDF compilado mediante el pdfLaTeX instalado. El proceso usa un directorio temporal, tiene límite de tiempo y deshabilita las llamadas al intérprete de comandos. Los recursos gráficos existentes se copian desde la carpeta elegida. Si falta una imagen PNG o JPEG con ruta relativa normal, el visor usa una imagen de sustitución y muestra su nombre.

Las carpetas de proyectos de fuente guardan el texto exacto en `documento.tex` y un marcador que permite reabrirlo. Las vistas de edición Word y PowerPoint requieren un documento proyectable al IR. La vista de PDF compilado da acceso a las construcciones que dependen de paquetes externos.

Se incluye la distribución original de TikZ-cd 1.0, LPPL 1.3, para preparar el paquete dentro de la carpeta temporal cuando la fuente lo utiliza. El archivo de CTAN tiene SHA-256 `c25abc529bd8a5fbc2155b3937584b657f8163776ea19240349039c9187e1515`. La compilación utiliza PGF y los paquetes estándar del equipo.

[Distribución y licencia de TikZ-cd en CTAN](https://ctan.org/pkg/tikz-cd)
