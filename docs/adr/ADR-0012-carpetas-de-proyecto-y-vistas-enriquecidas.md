# ADR-0012 — Carpetas de proyecto y vistas enriquecidas

## Estado

Aceptado para la fase 2.

## Decisión

Los proyectos nuevos se crean en una carpeta propia. `proyecto.tsync` conserva la instantánea del IR y `documento.tex` junto con `figuras/` es una proyección lista para herramientas LaTeX. El marcador `.texsync` distingue una carpeta gestionada de una ruta arbitraria. Rust crea y guarda las proyecciones y la instantánea con reemplazos atómicos por archivo. Las instantáneas `.tsync` anteriores se pueden abrir y guardar.

El contrato binario amplía campos opcionales y agrega los comandos de recorte y descarga de fuentes al final de la unión. La importación de imágenes del portapapeles usa el comando existente con bytes PNG. El recorte actual materializa la imagen dentro del proyecto y conserva su ancla. La descarga acepta las familias declaradas en el catálogo de Rust, verifica sus hashes y conserva la licencia en el caché.

El cuerpo representa el salto de página explícito con el carácter de avance de página. Las proyecciones lo traducen a una página nueva, al salto de Word, al comando LaTeX y al límite de diapositiva. El maquetador comparte la geometría matemática entre PDF y las vistas nativas, con tamaños por fragmento para fracciones y subíndices.
