# ADR-0031 — Gestor de referencias: fuentes, citas y estilos

Estado: aceptada (en construcción por etapas).

## Contexto

Hasta ahora una cita era lo que traía el archivo: en LaTeX, `\cite` con el número de su `\bibitem` o, con natbib, autor y año. En Word, el texto que dejó Word. No se podía insertar una cita nueva, cambiar de estilo (APA, Vancouver, IEEE...) ni traer fuentes de un `.bib` o por su DOI. El usuario lo pide como en Word y Zotero: elegir un estilo y que todas las citas y la bibliografía se adapten. Regla del proyecto: código abierto y reproducible, sin dependencias de licencia restrictiva.

## Decisión

1. **Las fuentes viven en el modelo.** `Document.Works` es la lista de obras (`Work`: clave, tipo, autores, título, revista o libro, año, volumen, número, páginas, editorial, lugar, edición, DOI, URL y los demás campos tal cual). El modelo no sabe de BibTeX ni de Word.
2. **Una cita es un campo `CITATION`, el mismo de Word** (`CITATION clave \m otra \p 45 \f "véase" \s "texto" \n \y`): claves, páginas, texto antes y después, sin autor o sin año. `CitationRequest` lo lee y lo escribe. No hace falta otro elemento del modelo, Word lo entiende y las citas importadas conservan su origen.
3. **Estilos propios, como datos y código del modelo.** APA 7, Vancouver, IEEE, Chicago autor-fecha, Harvard y MLA 9, escritos en C# sin motor externo. `Citations` compone la cita en el texto y la entrada de la bibliografía, con cursivas. `Document.CitationStyle` dice cuál se usa; al cambiarlo, `Fields.UpdateCitations` recompone todas las citas y la bibliografía, igual que la numeración.
4. **Importar es de los formatos.** BibTeX (`BibFile`) va con LaTeX en `TeXSync.Formats.Latex`; RIS y CSL-JSON, en `TeXSync.Formats.Bibliography`. Sin dependencias: dan obras del modelo. Buscar por DOI usa los metadatos abiertos de Crossref (CC0) solo cuando el usuario lo pide: es la única llamada a la red. Elsevier (Scopus) exige clave y condiciones propias; queda fuera salvo que el usuario lo decida.
5. **Al guardar.** En LaTeX, `\cite`, `\citep` o `\citet` y un `.bib` con las obras; el estilo se traduce a su `\bibliographystyle`. En Word, campos con su resultado y, en una etapa posterior, las fuentes de Word (`b:Sources`) para que Word también pueda cambiar de estilo.

## Etapas

1. ~~Modelo, estilos y citas en la página~~ (hecho).
2. ~~Importar `.bib`, RIS y CSL-JSON; buscar por DOI en Crossref~~ (hecho).
3. ~~Referencias › Citas y bibliografía: insertar cita (Ctrl+Alt+C), administrar fuentes, estilo y bibliografía~~ (hecho).
4. ~~Guardar las fuentes con el documento~~ (hecho). En Word, en su lista de fuentes (`b:Sources`, una parte `customXml` con sus propiedades), con el estilo en `SelectedStyle`: Word las ve en Administrar fuentes. En LaTeX, las fuentes son las del `.bib`: al guardar, ese `.bib` se reescribe solo si cambiaron, y las entradas que siguen igual quedan letra por letra, con comentarios y `@string`. El estilo pasa a `\bibliographystyle` (`apalike`, `IEEEtran`, `vancouver`, `chicago`, `agsm`; MLA, que no tiene uno en TeX Live, usa `plainnat`). Una cita nueva se escribe `\citep[antes][p.~5]{clave}` con natbib o `\cite[p.~5]{clave}` sin él, y la bibliografía de un documento de Word pasado a LaTeX es `\bibliography{referencias}` con su `referencias.bib`.

## Consecuencias

- Las citas que ya trae un `.tex` se ven como las compone LaTeX (números o autor y año): al cambiar de estilo cambia el `\bibliographystyle`, y en el editor, la bibliografía y las citas nuevas.
- Con varios `.bib`, los cambios en las fuentes no se guardan (se avisa).
- Las citas de un documento viejo siguen viéndose como antes hasta que se cambie de estilo o se inserte una nueva.
- Los estilos son nuestros: no se cargan archivos CSL. Añadir un estilo es añadir un caso en `Citations`.
