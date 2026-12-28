# ADR-0043: El PDF de LaTeX, en vivo

- **Estado:** aceptada (2026-12-28).
- **Contexto:** «Cómo queda en PDF» esperaba más de dos segundos tras la última tecla y repetía LaTeX desde cero, dos o tres veces. Mientras, el lado estaba vacío.

## Qué tardaba

Un informe de 8 páginas con pdfLaTeX y 7 imágenes, en la nube (TinyTeX 2026, Linux):

| Parte de una pasada | Antes | Ahora |
| --- | --- | --- |
| Volver a comprimir las imágenes con transparencia | 0.5 s | 0, copiadas |
| Leer los paquetes del preámbulo | 0.25 s | 0.02 s |
| Arrancar y leer el formato | 0.06 s | 0, ya abierto |
| Componer el texto y escribir el PDF | 0.15 s | 0.15 s |

## Decisión

1. **Dos clases de pasada.** Mientras se escribe, una **rápida** detrás de otra, siempre con lo último. Al parar 1.5 s, la **definitiva**, que es la orden corriente de siempre: el resultado no depende de ningún atajo y es el mismo, byte por byte salvo la fecha, que el de LaTeX solo.
2. **La rápida** (`TexCompiler.Quick.cs`) usa tres cosas hechas de antemano en la carpeta temporal:
   - El preámbulo ya leído, guardado como formato de TeX (`-ini` y `\dump`). Se rehace si cambia el preámbulo o cualquiera de los archivos que leyó. El código del documento va aparte, con una línea por cada una del preámbulo, para que los errores digan su línea.
   - Los PNG con transparencia o entrelazados, convertidos una vez en un PDF de una página con el mismo nombre: pdfTeX mira el contenido, no la extensión, y lo copia en vez de recomprimirlo.
   - Un pdfTeX abierto, con el preámbulo leído, que espera en su entrada qué archivo leer. Se cierra al minuto sin escribir, antes de una pasada corriente (tiene abierto el registro) y antes de cambiar paquetes (Windows no deja reemplazar un programa abierto).
3. **Si un preámbulo no se deja guardar, o las pasadas rápidas acaban en otras notas que la corriente, no se usa más con él** y se compila de la manera corriente.
4. **Cuántas pasadas** lo decide si cambiaron las notas de LaTeX (`.aux`, `.toc`…), no solo su aviso. BibTeX y Biber se ejecutan solo si cambian las citas o sus archivos. Un error a medio escribir no borra las notas: se vuelve a las de antes.
5. **El lado nunca está vacío.** Primero, el PDF con el nombre del documento que haya en su carpeta o el último que hizo TeXSync, el más nuevo; un aviso dice cuál es. Si lo escrito no compila, se queda el último bueno.
6. **Al cambiar de PDF** se cambia el archivo dentro de la misma vista (`PdfView.RenewAsync`): el sitio y el zoom siguen, y cada página se ve como estaba hasta que la nueva está dibujada.

## Límites

- Solo pdfLaTeX de TeX Live o TinyTeX. XeLaTeX y LuaLaTeX no pueden guardar sus letras en un formato, y MiKTeX usa otras órdenes: ahí se ve en vivo con pasadas corrientes, más despacio.
- El último PDF de los 30 documentos más recientes se guarda en la carpeta local de TeXSync (`pdf`).
