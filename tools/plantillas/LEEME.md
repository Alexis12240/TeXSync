# Generadores de las plantillas

Las plantillas que usa la app están en `src/TeXSync.App/Plantillas`, un archivo por plantilla y formato. Las de LaTeX se editan ahí mismo; las de Word y PowerPoint salen de estos programas, para poder revisar y repetir cada cambio.

- `python3 word.py` escribe las de Word en `word/`. Los índices salen vacíos: se llenan al abrirlas y guardarlas con TeXSync (Actualizar índice).
- `python3 powerpoint.py en-blanco.pptx carpeta` escribe las de PowerPoint. Necesita `python-pptx` y una presentación en blanco guardada con TeXSync.
- `fig.py` dibuja `img/grafica.png`, la gráfica de ejemplo. Necesita `matplotlib` y la guarda sin metadatos. La misma imagen va en `src/TeXSync.App/Plantillas` y dentro de cinco plantillas de Word: si se cambia por otra, sin metadatos en todas.

Todo está escrito desde cero, con datos inventados y sin logotipos ni archivos de otros. `[Título]`, `[Autor]` y `[Fecha]` se cambian por los del proyecto al crearlo, también en las propiedades del archivo.
