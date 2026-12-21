# ADR-0031 — Gestor de referencias: fuentes, citas y estilos

Estado: aceptada (en construcción por etapas).

## Contexto

Hasta ahora una cita era lo que traía el archivo: en LaTeX, `\cite` con el número de su `\bibitem` o, con natbib, autor y año. En Word, el texto que dejó Word. No se podía insertar una cita nueva, cambiar de estilo (APA, Vancouver, IEEE...) ni traer fuentes de un `.bib` o por su DOI. El usuario lo pide como en Word y Zotero: elegir un estilo y que todas las citas y la bibliografía se adapten. Regla del proyecto: código abierto y reproducible, sin dependencias de licencia restrictiva.

## Decisión

1. **Las fuentes viven en el modelo.** `Document.Works` es la lista de obras (`Work`: clave, tipo, autores, título, revista o libro, año, volumen, número, páginas, editorial, lugar, edición, DOI, URL y los demás campos tal cual). El modelo no sabe de BibTeX ni de Word.
2. **Una cita es un elemento propio.** `Citation` lleva las claves que cita, su forma (entre paréntesis, narrativa, solo autor o solo año) y lo que va antes y después (`véase`, `p. 5`). Las citas importadas conservan su origen: sin cambios se escriben byte a byte.
3. **Estilos propios, como datos y código del modelo.** APA 7, Vancouver, IEEE, Chicago autor-fecha, Harvard y MLA 9, escritos en C# sin motor externo. Cada estilo compone la cita en el texto y la entrada de la bibliografía, con cursivas. `Document.CitationStyle` dice cuál se usa; al cambiarlo, `Fields.Update` recompone todas las citas y la bibliografía, igual que la numeración.
4. **Importar es de los formatos.** BibTeX y RIS se leen en `TeXSync.Formats.Bibliography` (sin dependencias) y dan obras del modelo. Buscar por DOI usa los metadatos abiertos de Crossref (CC0) solo cuando el usuario lo pide: es la única llamada a la red. Elsevier (Scopus) exige clave y condiciones propias; queda fuera salvo que el usuario lo decida.
5. **Al guardar.** En LaTeX, `\cite`, `\citep` o `\citet` y un `.bib` con las obras; el estilo se traduce a su `\bibliographystyle`. En Word, campos con su resultado y, en una etapa posterior, las fuentes de Word (`b:Sources`) para que Word también pueda cambiar de estilo.

## Etapas

1. Modelo, estilos y citas en la página. 2. Importar `.bib` y RIS; buscar por DOI. 3. Pestaña Referencias: insertar cita, administrar fuentes, estilo y bibliografía. 4. Guardar en LaTeX (con el `.bib`) y en Word (con sus fuentes).

## Consecuencias

- Las citas de un documento viejo siguen viéndose como antes hasta que se cambie de estilo o se inserte una nueva.
- Los estilos son nuestros: no se cargan archivos CSL. Añadir un estilo es escribir una clase.
