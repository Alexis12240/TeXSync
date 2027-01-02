# Registro de decisiones de arquitectura de TeXSync

Registra aquí las decisiones sobre fronteras entre módulos, formatos de almacenamiento, el stack y el protocolo P2P. Las ADR 0001 a 0018 describen la versión anterior en Rust y WinUI 3 y se conservan como historia; la ADR 0019 las sustituye. Usa el formato `ADR-XXXX-titulo.md` y enlaza las decisiones que amplíen o sustituyan una anterior.

| ADR | Estado | Decisión |
| --- | --- | --- |
| [0019](ADR-0019-stack-dotnet-avalonia.md) | Vigente | Reescritura en C# .NET 10 con Avalonia; Word sin pérdidas por fragmentos originales. |
| [0020](ADR-0020-traductor-docx-hibrido.md) | Vigente | Word híbrido: `XmlReader` por fragmentos y clases del SDK de OpenXML solo para fragmentos ricos; renderizado de páginas en `TeXSync.Rendering`. |
| [0021](ADR-0021-edicion-sobre-la-pagina.md) | Vigente | Edición sobre la página: ediciones puras en el modelo, historial de documentos, mitades que heredan el origen y maquetación incremental. |
| [0022](ADR-0022-envoltorios-y-reparacion-al-guardar.md) | Vigente | Envoltorios editables (`Node.Wrapper`) en texto, bloques, filas y celdas, y reparación de esquema al guardar un documento editado. |
| [0023](ADR-0023-secciones-encabezados-y-pies.md) | Vigente | Secciones en la marca de párrafo, encabezados y pies de solo lectura y campos de página calculados al maquetar. |
| [0024](ADR-0024-ecuaciones-latex-y-ratex.md) | Vigente | Ecuaciones guardadas en LaTeX, traducidas de y hacia OMML en Word y dibujadas con RaTeX en `TeXSync.Rendering`. |
| [0025](ADR-0025-formatos-office-y-latex.md) | Vigente (Excel, propuesta) | Excel, PowerPoint y LaTeX sobre el modelo, con un módulo OOXML compartido (`Formats.OpenXml`) PowerPoint sobre el mismo `Document` y Excel pendiente de su raíz. |
| [0026](ADR-0026-portapapeles-con-formato.md) | Vigente | Copiar y pegar con formato: `Clipping` en el modelo, formato en proceso entre ventanas, formas y bloques de celdas, HTML del portapapeles en `TeXSync.Formats.Html` y RTF en `TeXSync.Formats.Rtf`. |
| [0027](ADR-0027-referencias-y-notas.md) | Vigente | Índice, referencias, citas, notas y números de ecuación en el modelo, con la notación de campos de Word; un solo cálculo (`Fields.Update`) y paso en los dos sentidos. |
| [0028](ADR-0028-figuras-en-pdf-con-pdfium.md) | Vigente | Figuras en PDF dibujadas con PDFium; a Word pasan como PNG y en LaTeX sigue el original. |
| [0029](ADR-0029-ortografia-con-hunspell.md) | Vigente | Ortografía con los diccionarios Hunspell de LibreOffice y un lector propio en `TeXSync.Spelling`, sin dependencias. |
| [0030](ADR-0030-exportar-a-pdf-e-imprimir.md) | Vigente | Exportar a PDF con el lienzo PDF de Skia, con las mismas páginas que se ven; imprimir manda ese PDF a la impresora elegida, sin otro programa. |
| [0032](ADR-0032-eps-con-interprete-propio.md) | Vigente | Figuras EPS dibujadas con un intérprete propio de PostScript, sin Ghostscript; a Word pasan como PNG y en LaTeX sigue el original. |
| [0033](ADR-0033-articulos-y-presentaciones.md) | Vigente | Artículo o presentación como dato del documento (`Document.Kind`), que fija el formato o la clase y no la página. Cómo se convierte uno en otro. |
| [0034](ADR-0034-abrir-pdf.md) | Vigente | Abrir un PDF como documento: se deducen párrafos, títulos, listas, tablas y figuras en `TeXSync.Formats.Pdf`. PDFium pasa a su propio módulo, `TeXSync.Pdfium`. El PDF nunca se sobrescribe. |
| [0035](ADR-0035-codigo-y-vistas.md) | Vigente | Editar LaTeX en su código, dentro de la ventana, con AvaloniaEdit. El documento sigue siendo uno: el código se vuelve a leer con sus páginas. |
| [0036](ADR-0036-proyectos-historial-y-comentarios.md) | Vigente | Proyectos `.tsync` como ZIP con el documento, sus archivos y sus versiones; historial y comentarios aparte para los demás formatos; el original se guarda antes de escribir encima. |
| [0037](ADR-0037-pdf-tal-cual.md) | Vigente | Un PDF se abre y se cambia sin convertirlo, y al exportar puede llevar dentro su original. |
| [0038](ADR-0038-dibujos-de-latex.md) | Vigente | LaTeX hace solo los dibujos (TikZ, pgfplots y otros paquetes); van a Word y PowerPoint como imagen con su código dentro, y vuelven como código. |
| [0039](ADR-0039-latex-pequeno.md) | Vigente | El LaTeX del equipo o uno pequeño descargado, que agrega solo los paquetes que falten y comprueba lo que se escribe. |
| [0040](ADR-0040-instalador-y-canales.md) | Vigente | Un solo `.exe` que instala y actualiza sin permisos de administrador; canales estable y preliminar firmados, en GitHub. |
| [0041](ADR-0041-notas-del-orador.md) | Vigente | Las notas del orador, un solo dato para PowerPoint y Beamer: se escriben bajo la diapositiva y no la reescriben. |
| [0042](ADR-0042-elegir-latex-y-sus-paquetes.md) | Vigente | Elegir entre los LaTeX del equipo, en general y por documento, y administrar sus paquetes con permiso. La conexión elige entre IPv6 e IPv4. |
| [0043](ADR-0043-pdf-en-vivo.md) | Vigente | El PDF de LaTeX se rehace mientras se escribe con pasadas rápidas (preámbulo e imágenes ya hechos, un pdfTeX esperando); el definitivo sale de una pasada corriente. |
| [0044](ADR-0044-latex-con-el-aspecto-de-su-pdf.md) | Vigente | Un `.tex` con la letra, los espacios, las tablas y el encabezado de su PDF. |
| [0045](ADR-0045-lo-que-el-pdf-declara.md) | Vigente | Al abrir un PDF mandan sus marcadores y sus etiquetas de títulos, tablas y fórmulas, si son de fiar. |
| [0046](ADR-0046-plantillas-como-archivos.md) | Vigente | Las plantillas son archivos de su formato con marcas; propias, miniaturas y propiedades del archivo entre formatos. |
| [0047](ADR-0047-presentaciones-con-su-diseno-en-latex.md) | Vigente | De PowerPoint a LaTeX y de vuelta con fondos, colores y cada objeto en su sitio. |
| [0048](ADR-0048-reportes-de-fallos.md) | Vigente | Los fallos se cuentan sin datos de nadie, con permiso, a un buzón que los junta en GitHub. |
| [0049](ADR-0049-recorte-marco-y-paginas-de-pdf.md) | Vigente | Recorte arrastrando los bordes, marco de las imágenes y páginas de un PDF puestas en el documento, que siguen siendo un PDF al pasar por Word. |
| [0052](ADR-0052-motor-de-conversion.md) | Vigente | El motor de conversión en su módulo (`TeXSync.Conversion`): inventario del contenido, aviso de lo que no pasó y matriz de conversión. |
| [0053](ADR-0053-markdown-rtf-html-y-texto.md) | Vigente | Markdown, RTF, HTML y texto: se abren como un documento nuevo y se exportan, sin guardar en ellos. |
| [0001](ADR-0001-contrato-binario-ffi-v1.md) | Histórica | ABI C v1, mensajes FlatBuffers con identificador `TSV1`, concurrencia por handle y propiedad de los búferes. |
| [0002](ADR-0002-convergencia-de-texto.md) | Histórica | Convergencia de réplicas Automerge y validación de deltas. WebRTC y SQLite quedan diferidos. |
| [0003](ADR-0003-contenido-academico.md) | Histórica | Figuras, ecuaciones y citas ancladas al cuerpo del documento. |
| [0004](ADR-0004-proyectos-y-edicion-latex.md) | Histórica | Instantánea `.tsync` y edición de la proyección con `ApplyLatex`. |
| [0005](ADR-0005-edicion-de-diapositivas.md) | Histórica | Proyección y edición de texto de diapositivas. |
| [0006](ADR-0006-figuras-en-pdf.md) | Histórica | Maquetación y salida PDF de figuras PNG y JPEG. |
| [0007](ADR-0007-archivos-latex-y-anclas-del-esquema.md) | Histórica | Los anclajes y las rutas LaTeX siguen vigentes. RichEditBox sustituyó a Monaco como editor. |
| [0008](ADR-0008-editor-nativo-y-revision-latex.md) | Histórica | Editor nativo con RichEditBox y revisión local de LaTeX. |
| [0009](ADR-0009-anclas-de-figuras-desde-word-y-latex.md) | Histórica | `MoveFigure` traduce coordenadas de página a un ancla. También se pueden mover bloques de figura desde LaTeX. |
| [0010](ADR-0010-edicion-directa-y-formulas-en-vistas.md) | Histórica | Edición directa sobre una revisión del documento y salida de fórmulas a Word y PDF. |
| [0011](ADR-0011-formulas-compuestas-y-edicion-en-vivo.md) | Histórica | Fórmulas compuestas en la IR y proyección a las vistas y exportadores. |
| [0012](ADR-0012-carpetas-de-proyecto-y-vistas-enriquecidas.md) | Histórica | Carpetas con marcador `.texsync`, instantánea, fuente LaTeX y figuras. |
| [0013](ADR-0013-inicio-y-compilacion-de-fuentes-completas.md) | Histórica | Inicio nativo, proyectos recientes y compilación de fuentes LaTeX completas. |
| [0014](ADR-0014-contenido-de-office-y-tablas.md) | Histórica | Importación del contenido admitido de Office, tablas en la IR y edición de celdas. |
| [0015](ADR-0015-seleccion-y-edicion-entre-vistas.md) | Histórica | Selección entre vistas, edición de líneas LaTeX, SyncTeX y alineación de figuras. |
| [0016](ADR-0016-motor-latex-y-preparacion.md) | Histórica | Preparación de TinyTeX-1 para Windows a partir del ejecutable autoextraíble verificado con SHA-256. |
| [0017](ADR-0017-compilacion-latex-y-recursos-vinculados.md) | Histórica | Selección de motor, recursos vinculados, paquetes auxiliares y vista rápida LaTeX. |
| [0018](ADR-0018-edicion-de-hoja-y-reubicacion.md) | Histórica | Edición sobre la hoja, `ReanchorFigure` por desplazamiento UTF-8 y soporte de figuras y tablas en el adaptador PowerPoint. |
