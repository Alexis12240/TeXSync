<!-- SPDX-License-Identifier: Apache-2.0 -->
# ADR-0022 — Visor Word y biblioteca de citas

**Estado:** Vigente.

El IR guarda la colocación de figuras, el recorte reversible, el pie, la forma y el grupo en el objeto académico original. El recorte conserva los bytes de la imagen. Las entradas bibliográficas se almacenan por clave en el documento CRDT y las referencias nativas se anclan al texto. Las instantáneas anteriores usan los valores predeterminados cuando falta una propiedad.

El adaptador LaTeX traduce el ajuste de texto, los grupos y el recorte a la sintaxis correspondiente. Las modificaciones sobre código existente emplean rangos de comandos y preservan los comentarios y los entornos literales. La biblioteca nativa puede conservar referencias sin insertar una copia por cada uso.

El esquema compartido amplía el ABI TSV1 con mensajes al final de la unión. La API de escritorio dirige los movimientos de figura a UpdateFigurePlacement. Los discriminantes anteriores siguen disponibles para clientes ABI v1. La forma se almacena como una propiedad semántica que acompaña su representación raster para conservar la compatibilidad con los exportadores existentes.

El visor Word usa WinUI y Win2D. Los servicios de metadatos DOI y del corrector de Windows viven fuera de la UI. El DOI se consulta al solicitar la importación y el resultado se revisa en el formulario antes de guardarlo.
