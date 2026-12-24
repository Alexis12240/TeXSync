# ADR-0037: Un PDF se abre tal cual y puede llevar su original

- **Estado:** Vigente. Cambia de la [ADR-0034](ADR-0034-abrir-pdf.md) qué pasa al abrir un PDF; deducir un documento sigue igual, pero solo cuando se pide.
- **Fecha:** 2026-12-24

## Contexto

Al abrir un PDF, TeXSync lo convertía en documento. Para llenar una solicitud, poner una nota o corregir una fecha eso sobra, y lo deducido nunca es idéntico. Para cambios grandes, en cambio, no basta con tocar el PDF: hace falta su documento.

## Decisión

1. **Abrir un PDF enseña sus páginas sin convertirlas.** `PdfEditor` (`TeXSync.Pdfium`) lo cambia: texto, notas, resaltados, dibujos, campos, imágenes, líneas y páginas. `PdfView` (`TeXSync.Rendering`) lo enseña; la app no conoce PDFium.
2. **`PdfEditor` toma el cerrojo de PDFium solo durante cada orden**, porque el archivo está abierto mucho tiempo y se dibuja desde otro hilo.
3. **Deshacer vuelve a los bytes de antes de cada cambio**, con un tope de 300 MB. PDFium no sabe deshacer.
4. **Un PDF no se guarda solo**: se guarda con Ctrl+S, y al cerrar se pregunta.
5. **Corregir una línea reescribe solo los trozos distintos**, con su misma letra si ya tiene los signos que hacen falta en esa página y, si no, con la corriente más parecida. No recoloca los demás renglones.
6. **Al exportar, el PDF puede llevar dentro su original**: un `.tsync` adjunto con el documento, sin historial. Se pregunta cada vez, salvo que en la configuración se elija siempre o nunca.
7. **Editar el original** lo saca a la carpeta de proyectos y, al guardarlo, vuelve a crear el PDF. Si el PDF tiene marcas, firma o cambios propios, se crea otro con otro nombre.
8. **Rehacer como documento** es la conversión de la ADR-0034, siempre en una copia.

## Consecuencias

- Quien reciba un PDF con su original puede abrirlo: por eso se pregunta y no van las versiones.
- PDFium no enlaza una nota con otra: las respuestas van en el texto de la misma nota, y «Resuelta» solo la entiende TeXSync.
- Cambiar un PDF firmado invalida la firma; se avisa al abrirlo.
- El texto nuevo admite el alfabeto latino de Windows; otros signos se rechazan en vez de salir mal.
- Los campos de las páginas traídas de otro PDF pueden dejar de poder llenarse.
