# ADR-0021: Edición sobre la página

- **Estado:** Vigente. Amplía la [ADR-0020](ADR-0020-traductor-docx-hibrido.md).
- **Fecha:** 2026-12-07

## Contexto

La vista de páginas debe editarse como en Word: cursor, selección, escritura, deshacer y rehacer, y mover o redimensionar imágenes con el ratón. Cada pulsación cambia el modelo y la vista debe responder al instante también en documentos de mil páginas, sin perder la fidelidad byte a byte de lo que no se toca.

## Decisión

1. **Ediciones puras en el modelo.** `TeXSync.Model.Editing` escribe, parte, une, borra y da formato sobre posiciones `TextPosition` (ruta de bloque `BlockPath` y desplazamiento en el texto del párrafo). Cada edición devuelve un documento nuevo que comparte los nodos sin cambios. Deshacer es volver al documento anterior: el historial guarda documentos, no operaciones inversas.
2. **Las mitades heredan el origen.** Al partir un párrafo o un fragmento de texto, las dos mitades conservan el `Origin` del original para heredar estilo y propiedades no modeladas (fuente, color, sangría). El escritor de Word escribe la segunda aparición de un origen como copia: etiqueta nueva y sin lo previo al elemento, de modo que no se duplican marcadores, `paraId` ni saltos de sección.
3. **Maquetación incremental.** `TeXSync.Rendering` guarda los trozos maquetados de cada bloque por identidad del objeto (`ConditionalWeakTable`). Al editar solo se maqueta el bloque que cambió y se vuelven a colocar los demás. Cada elemento dibujado lleva la ruta de su párrafo o celda para situar el cursor, la selección y las imágenes.
4. **Editor sin controles.** `DocumentEditor` traduce gestos (clic, flechas, escritura, arrastre de asas) en ediciones y se prueba sin ventana con Avalonia.Headless. `DocumentView` solo convierte la entrada de Avalonia en llamadas al editor y dibuja.

## Consecuencias

- La selección no cruza contenedores: si empieza en una celda, se recorta a esa celda, como en Word.
- Las imágenes en línea se redimensionan; las flotantes además se mueven y pasan a posición por desplazamiento desde su marco. Insertar imágenes nuevas, el ajuste del texto alrededor de flotantes y la entrada con IME quedan pendientes.
- El banco de fidelidad sigue en 116 de 116 documentos sin pérdidas.
