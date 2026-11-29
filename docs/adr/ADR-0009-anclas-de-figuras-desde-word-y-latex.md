# ADR-0009 · Anclas de figuras desde Word y LaTeX

**Estado** · Aceptado

La vista interna Word usa la página maquetada en Rust para documentos de texto y figuras. Al arrastrar una figura se envían el índice del recurso, la revisión, la página y las coordenadas de destino mediante `MoveFigure`, añadido al final de la unión FlatBuffers v1. `texsync-layout` traduce el destino a una posición válida del texto. La IR cambia el ancla del mismo elemento CRDT y conserva su identidad, contenido y ruta LaTeX. Una revisión obsoleta o un destino fuera de página se rechaza.

`ApplyLatex` acepta mover bloques completos de figuras existentes entre los fragmentos del cuerpo. Las figuras se identifican por la ruta canónica de exportación y deben aparecer una sola vez con su pie y su bloque intactos. El orden relativo de ecuaciones y citas sigue protegido. La edición del ancla se guarda en el formato existente. La posición se expresa respecto al texto y se recalcula al paginar. La vista Word interna admite el arrastre en documentos de texto y figuras.
