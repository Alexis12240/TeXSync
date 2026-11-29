# ADR-0011 — Fórmulas compuestas y edición en vivo

## Estado

Aceptado para la fase 2.

## Decisión

El IR representa expresiones compuestas con símbolos, grupos, fracciones, raíces y subíndices y superíndices. Las estructuras se guardan en un campo opcional junto al texto simplificado que entienden las versiones anteriores. Las ecuaciones previas conservan su representación. Los límites de tamaño y profundidad se validan en el IR. Exportar a Word usa la estructura OMML. El PDF representa las ecuaciones compuestas en una línea mientras las fracciones de bloque conservan su presentación vertical.

Las vistas editables envían cada cambio de texto a la sesión Rust a través de los comandos de reemplazo existentes. Reutilizan la revisión devuelta y el rango vigente para la siguiente entrada. Los demás paneles proyectan los cambios y el campo activo conserva el foco. Esc restaura el texto anterior al inicio de la edición. El protocolo binario conserva su esquema y sus símbolos.
