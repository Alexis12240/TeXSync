# ADR-0052: Un motor de conversión que dice lo que no pasó

- **Estado:** Vigente. Amplía la [ADR-0025](ADR-0025-formatos-office-y-latex.md) y la [ADR-0033](ADR-0033-articulos-y-presentaciones.md).
- **Fecha:** 2027-01-02

## Contexto

Cada formato sabía ir y volver del modelo, pero lo que hay que preparar para pasar de uno a otro (artículo o presentación, página, figuras en píxeles) estaba en la app, donde ni las pruebas ni las herramientas lo podían medir. El banco de fidelidad solo comparaba un formato consigo mismo, así que no se veía qué se perdía al convertir. Al medirlo con unos 230 documentos salió que PowerPoint a Word perdía las notas del orador, y que lo que iba dentro de una celda o de un cuadro no llegaba a una diapositiva. Y a quien guardaba en otro formato no se le decía nada.

## Decisión

1. **Un módulo, `TeXSync.Conversion`, es el único sitio donde se decide cómo se adapta un documento a su destino.** Conoce los formatos y el dibujo; ellos no lo conocen a él. La app guarda y abre con él, y solo añade lo que pide LaTeX instalado (`TexDrawings`).
2. **El modelo sabe hacer inventario** (`DocumentContents`): palabras, títulos, listas, tablas, imágenes, ecuaciones, notas, comentarios y vínculos, sin importar dónde está cada cosa. Comparar dos inventarios dice qué falta. No cuenta lo que se recalcula (índices, números de página), lo borrado con control de cambios ni lo oculto.
3. **Al guardar en otro formato se avisa de lo que no pasó**, comparando el documento con lo ya preparado. No hace falta volver a leer el archivo, así que cuesta poco aunque el documento sea grande. Un título que solo cambia de aspecto no se avisa.
4. **La matriz de conversión** (`TeXSync.Fidelity convert`) pasa cada documento a los demás formatos, lo vuelve a leer, cuenta las pérdidas y valida el esquema de Office. `TeXSync.Fidelity edit` hace ediciones al azar, siempre las mismas con la misma semilla, guarda, reabre y compara.
5. **Las notas del orador van en un artículo tras su diapositiva**, con el estilo «Notas del orador», y al volver a presentación son otra vez notas.
6. **En una celda o un cuadro de una diapositiva solo cabe texto.** Las imágenes y las tablas que tenía dentro van detrás, como objetos de la diapositiva. Una tabla de una sola celda con otras cosas dentro es un marco y desaparece; una interior de una sola fila o columna solo reparte el espacio y queda como texto.
7. **Un `.docx` con prefijos XML sin declarar se abre igual**, con los habituales de Office, y al guardarlo se escribe bien. Al guardar se comprueba que ningún fragmento movido deje un prefijo sin declarar; si no falta ninguno, el archivo no cambia.

## Límites

- Una nota al pie va entre paréntesis en una diapositiva, y un comentario no pasa a otro formato. Se avisa.
- Un vínculo a otra parte del mismo documento queda como texto en una diapositiva.
- Una imagen que solo está enlazada, sin sus datos en el archivo, no se puede pasar.
- El inventario cuenta; no compara el aspecto ni el orden. El aspecto se mide con `TeXSync.Render`.
- PDF como destino se exporta dibujando sus páginas ([ADR-0030](ADR-0030-exportar-a-pdf-e-imprimir.md)), no por aquí.
