# Paridad con Word: qué hay y qué falta

Inventario del editor de Word de TeXSync frente a Word de escritorio, ordenado por lo que más se nota al cambiar
de uno a otro. Complementa la [referencia de la cinta](referencia-cinta-word.md), que detalla cada control.

Leyenda: ✅ hecho · 🟡 a medias · ⬜ falta.

La columna LaTeX dice si la función pasa a un `.tex`: ↔ en los dos sentidos · → solo al exportar (al abrir un `.tex` no se reconoce o se pierde algo) · ✗ no pasa · «·» no aplica.

## Abrir, ver y guardar

| Función | Estado | LaTeX | Nota |
| --- | --- | --- | --- |
| Abrir y guardar `.docx` sin perder nada | ✅ | · | Lo que no se edita se conserva byte a byte. |
| Abrir y guardar `.tex`, y pasar de Word a LaTeX y al revés | ✅ | ↔ | Al guardar solo cambia lo editado. Índices, referencias, citas, notas, vínculos números de ecuación e imágenes con el texto alrededor pasan en los dos sentidos, con el aspecto del original. Los archivos de `\input` se editan como parte del documento. Las figuras en PDF y EPS se ven y pasan a Word. Las fuentes de un `.bib` se editan en Referencias › Fuentes y se guardan en él. |
| Documento nuevo en blanco (Archivo › Nuevo) | ✅ | · | Ctrl+N; Carta o A4 según la región, con los estilos de Word. Se abre al iniciar sin archivo. |
| Páginas, márgenes, secciones, orientación y tamaño | ✅ | ↔ | |
| Estilos, listas, tabulaciones, sangrías e interlineado | ✅ | ↔ | |
| Imágenes en línea y flotantes | ✅ | ↔ | También delante y detrás del texto, y en encabezados y pies. En LaTeX los formatos que no admite (SVG, EMF, WMF, GIF...) van convertidos a PNG. Las que van delante o detrás se colocan con TikZ y piden compilar dos veces. |
| Formas, cuadros de texto y grupos | ✅ | → | En LaTeX son dibujos de TikZ, con sus líneas, flechas, rellenos, giro y texto. Al abrir el `.tex` se conservan como código, sin editarse como formas. No pasan el arte del borde de página, y una imagen de relleno en mosaico sale estirada. |
| Ecuaciones | ✅ | ↔ | Se escriben en LaTeX. |
| Tablas (vista) | ✅ | ↔ | Estilos, bordes, sombreado, celdas combinadas y alineación vertical. |
| Encabezados y pies | ✅ | ↔ | Se ven con números de página y se editan en la página (ver Insertar). |
| Columnas de texto | ✅ | ↔ | Disposición › Columnas: una, dos, tres, izquierda y derecha, y línea entre columnas. El texto llena una columna y sigue en la siguiente; el salto de columna funciona. Se leen y se guardan en Word (w:cols, también de anchos distintos). Antes de un salto de sección continuo las columnas se equilibran y acaban a la misma altura, como en Word. En LaTeX son `multicols` (también se lee `twocolumn`). Falta un cuadro para medidas a mano. |
| Notas al pie y notas finales | ✅ | ↔ | Se ven numeradas, con su texto al pie o al final, y ese texto se edita en la página: un clic en él entra en la nota y uno fuera vuelve al cuerpo. En Word, una nota editada se reescribe en su sitio y las demás quedan igual byte a byte. Las notas al final de Word van al pie en LaTeX, con un aviso. |
| Comentarios | ✅ | ✗ | Se ven: el tramo comentado resaltado y, en el margen, un globo con las iniciales del autor; al pasar el ratón, el autor, la fecha y el texto. Un clic en el globo abre la conversación: cambiar el texto, responder, resolverla (el globo se atenúa y el tramo deja de resaltarse) o volver a abrirla, y eliminarla con sus respuestas; Revisar › Anterior y Siguiente las recorren. En Word, uno editado se reescribe en su sitio y los demás quedan igual byte a byte; las respuestas y lo resuelto van en commentsExtended.xml, como en Word 2013 y posteriores. Faltan un panel lateral de globos e imprimirlos. |
| Control de cambios | ✅ | ✗ | Revisar › Control de cambios (Ctrl+Mayús+E): lo escrito queda subrayado en verde y lo borrado, tachado en rojo, a nombre del usuario y con fecha; borrar lo que uno mismo insertó lo quita de verdad. Aceptar y Rechazar (el cambio del cursor o la selección, y pasa al siguiente; o todos), Anterior y Siguiente, y un globo con autor y fecha al pasar el ratón. Los cambios de formato de letra (negrita, fuente, color, cuadro Fuente...) también quedan controlados con el formato de antes; aceptarlos lo deja y rechazarlos vuelve a él. Los finales de párrafo también: Intro deja uno insertado y Retroceso o Supr sobre uno lo deja eliminado (o lo quita, si era una inserción propia); al aceptar o rechazar, los párrafos quedan separados o se unen. Los cambios de formato de párrafo (alineación, sangrías, espaciado, estilo, listas, bordes...) también: rechazarlos devuelve el formato de antes. Una barra en el margen izquierdo marca cada línea con cambios. Se leen y se guardan en Word (w:ins, w:del, w:rPrChange, w:pPrChange, la marca de párrafo en w:pPr/w:rPr y w:trackRevisions). Faltan los movimientos como tales, un color por autor y el panel de revisiones. |
| Exportar a PDF e imprimir | ✅ | · | Archivo › Exportar PDF e Imprimir (Ctrl+P), con las mismas páginas que se ven ([ADR-0030](adr/ADR-0030-exportar-a-pdf-e-imprimir.md)). El texto del PDF se puede buscar y copiar. El cuadro Imprimir elige la impresora (las del sistema), las copias, las páginas (todas, la actual o intervalos como 1-3, 5, 8-), las caras y las páginas por hoja (1, 2, 4, 6, 8 o 16), con la vista previa de cada hoja al lado. A doble cara: en macOS y Linux lo hace la impresora (lp -o sides); en todos, a mano como en Word: primero las caras de delante y, tras voltear las hojas, los dorsos. En Windows imprime el programa de PDF del sistema y en macOS y Linux, lp. Faltan marcadores y enlaces en el PDF. |
| Documentos recientes y autoguardado | ✅ | · | Recientes en Archivo (los 15 últimos; si uno ya está abierto, va a su ventana). Autoguardado en el mismo archivo, a los pocos segundos de cada cambio, si se activa. Copia de recuperación cada dos minutos en `%LOCALAPPDATA%\TeXSync\Recuperación`: si TeXSync se cierra de golpe, al volver a abrirlo aparece el documento con sus cambios. Al cerrar con cambios pregunta si guardarlos. |

## Escribir y editar

| Función | Estado | LaTeX | Nota |
| --- | --- | --- | --- |
| Escribir, borrar, seleccionar, deshacer y rehacer | ✅ | · | |
| Cortar, copiar y pegar con formato | ✅ | · | Dentro de TeXSync viajan estilos, listas, tablas, imágenes, ecuaciones, formas, cuadros de texto y grupos (también entre ventanas y entre archivos); Pegar solo texto en el menú contextual. Varias celdas seleccionadas se copian como bloque: dentro de otra tabla sobrescriben sus celdas desde la del cursor (añadiendo filas si hacen falta) o, desde «Opciones de pegado de tabla», se anidan o entran como filas nuevas, y fuera entran como tabla nueva; Suprimir las vacía sin quitarlas. |
| Pegar con formato desde Word o la web, y copiar hacia ellos | ✅ | · | Por HTML y, si un programa no lo da, por RTF (WordPad, Outlook), con lectores propios: párrafos, títulos, listas (también las de Word y WordPad), negrita, cursiva, subrayado, fuente, tamaño, color, alineación, sangrías, tablas con celdas combinadas y anidadas, imágenes incrustadas o locales (también EMF, WMF, TIFF y SVG) y, por RTF, formas, cuadros de texto y grupos, con su giro, degradado, relleno de imagen y contorno libre. Hacia otros programas se copia como HTML y como RTF (con las imágenes flotantes en su sitio y las GIF, BMP, TIFF y SVG convertidas a PNG). No se traen las imágenes enlazadas de la red. |
| Arrastrar texto seleccionado | ✅ | · | Se arrastra la selección y una raya marca dónde caerá; con Ctrl se copia. Lleva su formato y se deshace en un paso. Con el control de cambios activo, un clic sobre la selección solo pone el cursor. |
| Menú contextual (clic derecho) | ✅ | · | Cortar, copiar, pegar, pegar solo texto, Párrafo y, en una tabla, insertar, eliminar, combinar, dividir y seleccionar. Sobre la selección no la pierde. «Fuente...» espera al cuadro Fuente. |
| Doble clic para seleccionar una palabra y triple clic para un párrafo | ✅ | · | Arrastrar después crece de palabra en palabra o de párrafo en párrafo. |
| Buscar y reemplazar | ✅ | · | Cuerpo, tablas y formas (en un encabezado, mientras se edita). Faltan comodines. |
| Ortografía (subrayado rojo y sugerencias) | ✅ | · | Español e inglés con los diccionarios Hunspell de LibreOffice y un lector propio ([ADR-0029](adr/ADR-0029-ortografia-con-hunspell.md)). Cada párrafo se revisa en su idioma. El menú contextual ofrece sugerencias, Omitir todo y Agregar al diccionario. Faltan el panel Revisar, la gramática, más idiomas y las palabras compuestas. |
| Autocorrección (mayúscula inicial, comillas, «-» → «—», listas automáticas) | ✅ | · | Comillas tipográficas, ©, ®, ™, flechas, puntos suspensivos, raya y guion largo, mayúscula al empezar frase (respeta abreviaturas, direcciones y palabras como iPhone) y listas con «1. », «a) », «- » o «* ». Ctrl+Z justo después deshace solo la corrección. Falta la lista de reemplazos editable y un interruptor en la interfaz. |
| Sugerencias de texto mientras se escribe | ⬜ | · | Word las tiene en Microsoft 365 y dependen de la nube. Opcional. |
| Contar palabras | ✅ | · | En la barra de estado. |

## Formato

| Función | Estado | LaTeX | Nota |
| --- | --- | --- | --- |
| Fuente, tamaño, negrita, cursiva y subrayado | ✅ | ↔ | Si la fuente no está instalada se usa otra con las mismas medidas (Carlito por Calibri, Liberation Serif por Times New Roman...). En LaTeX, con fontspec. |
| Color de fuente y resaltado | ✅ | ↔ | Paletas con los colores de Word; el botón aplica el último elegido. Un resaltado que no es de los de Word se guarda como sombreado del texto. En LaTeX el resaltado sale con `\colorbox`, que no parte la línea. |
| Tachado, subíndice, superíndice y versalitas | ✅ | ↔ | Ctrl+= y Ctrl+Mayús++. El tachado doble se lee, se ve y se guarda (cuadro Fuente). En LaTeX el tachado usa ulem, y sin ulem el documento compila igual, sin tachar. |
| Tipos de subrayado | ✅ | ↔ | Flecha junto a Subrayado: sencillo, solo palabras, doble, grueso, punteado, discontinuo y ondulado (el ondulado se dibuja con rayas cortas). Se leen y guardan en Word; las variantes de Word sin equivalente van al tipo más parecido solo si se editan. En LaTeX son los de ulem; el grueso y el de palabras quedan sencillos. |
| Copiar formato (brocha) y borrar formato | ✅ | · | Clic para una vez, doble clic para varias y Esc para terminar; Ctrl+Mayús+C y Ctrl+Mayús+V. Copia el formato de letra, no el del párrafo. Borrar formato conserva las listas; Ctrl+Espacio quita solo el de la letra. |
| Cambiar mayúsculas y minúsculas | ✅ | · | Botón Aa: tipo oración, minúsculas, MAYÚSCULAS, cada palabra e invertir. Cambia las letras sin tocar el formato de cada tramo. |
| Cuadro Fuente | ✅ | · | Ctrl+D o el iniciador del grupo: tipo, estilo, tamaño, color, subrayado y efectos (tachado y doble tachado, superíndice, subíndice, versalitas y mayúsculas), con vista previa. Solo aplica lo que se cambió. Faltan el espaciado entre caracteres y el texto oculto. |
| Alineación, sangrías, espaciado e interlineado, cuadro Párrafo | ✅ | ↔ | Entre dos párrafos queda el mayor de sus dos espacios, como mide Word. Del corpus, 93 de 103 documentos tienen en TeXSync las mismas páginas que en Word, y 86 de 92 las tienen en el PDF de LaTeX. |
| Títulos numerados (1, 1.1, 1.1.1) | ✅ | ↔ | La lista multinivel enlazada a los estilos de título da los números en Word, en la página y en el índice; en LaTeX son `\section`, `\subsection`..., y un título sin número, `\section*`. |
| Viñetas y numeración | ✅ | ↔ | La flecha de cada botón abre su biblioteca: viñetas (•, ○, ■, ◆, ➤, ✓, –, ★) y números (1. 1) I. A. a) a. i.). Con el cursor en una lista cambia toda la lista en su nivel, como en Word; fuera de ella empieza una nueva. Se guarda en Word como una lista nueva de numbering.xml. Faltan definir una viñeta con cualquier símbolo o imagen y un formato de número propio. |
| Sombreado y bordes de párrafo | ✅ | ✗ | Botones Sombreado y Bordes del grupo Párrafo. Los párrafos seguidos con los mismos bordes van en un solo marco, como en Word. Se leen y guardan en Word (también los del estilo); en LaTeX el párrafo va sin ellos y se avisa. |
| Galería de estilos | ✅ | ↔ | Clic derecho en un estilo: Modificar (nombre, fuente, tamaño, color, negrita, cursiva, alineación, interlineado, espaciado y sangrías) y Actualizar para que coincida con la selección; el botón + crea un estilo con el formato del párrafo del cursor y se lo aplica. Los estilos basados en el modificado cambian en lo que heredan, como en Word. En Word se escriben en styles.xml solo las propiedades cambiadas; en LaTeX el texto lleva el aspecto del estilo. Faltan estilos de carácter y de lista y el panel Estilos. |
| Regla con sangrías y tabulaciones | ✅ | · | Vista › Regla. Muestra márgenes, escala en centímetros desde el margen, sangrías (primera línea, francesa, izquierda y derecha) y tabulaciones del párrafo; todo se arrastra, también los márgenes de la página. Un clic pone una tabulación del tipo elegido en el cuadro de la izquierda (izquierda, centro, derecha, decimal) y arrastrarla fuera la quita; las del estilo se anulan como en Word. En columnas va de borde a borde de la columna. Las tabulaciones propias del párrafo ya se guardan en Word. Faltan la regla vertical, los bordes de celda de tabla en la regla y el doble clic para abrir el cuadro Párrafo. |
| Mostrar marcas de formato (¶) | ✅ | · | Vista › Marcas de formato (Ctrl+Mayús+8): punto en los espacios, flecha en las tabulaciones, ↵ en los saltos de línea y ¶ al final de cada párrafo. No se imprimen. |

## Insertar

| Función | Estado | LaTeX | Nota |
| --- | --- | --- | --- |
| Imagen, salto de página, salto de sección y ecuación | ✅ | ↔ | |
| Tabla | ✅ | ↔ | Cuadrícula para elegir el tamaño, o filas y columnas a mano. |
| Encabezado, pie y número de página | ✅ | ↔ | Doble clic para editarlos, texto, imágenes y tablas; primera página y pares e impares diferentes. Número de página a la izquierda, centrado o a la derecha, con su cuadro de formato (romanos, letras, capítulo, empezar en N) para cada sección; Vincular al anterior y Quitar encabezado o pie. Faltan las galerías de diseños. |
| Formas y cuadro de texto nuevos | ✅ | → | Insertar › Formas, por grupos como en Word (líneas, rectángulos, formas básicas con polígonos, cruz y corazón, flechas, diagrama de flujo, estrellas y llamadas), y Cuadro de texto: se dibujan arrastrando sobre la página (un clic las pone con su tamaño; Esc cancela), quedan seleccionadas para moverlas o cambiarles el tamaño y se escribe en ellas. Se guardan en Word como formas de DrawingML con su forma predefinida, y en RTF y VML con su contorno; en LaTeX, como dibujos de TikZ. Falta el panel de formato de forma (relleno, contorno, efectos). |
| Vínculo, marcador y referencia cruzada | ✅ | ↔ | Vínculo (Ctrl+K) a una página, un correo o un marcador: crearlo, cambiarlo, quitarlo y seguirlo con Ctrl+clic. En Word lleva el estilo Hyperlink. Marcador (Ctrl+Mayús+F5): agregar, eliminar e ir a él. Referencia cruzada al texto, el número o la página de un título, una leyenda o un marcador, que se pone al día sola. Faltan vínculos en el PDF exportado. |
| Citas y bibliografía (APA, Vancouver, IEEE, Chicago, Harvard, MLA) | ✅ | ↔ | Insertar cita (Ctrl+Alt+C) y bibliografía, administrar fuentes, importarlas de BibTeX, RIS o CSL-JSON, o traerlas por DOI de Crossref. Al cambiar de estilo se recomponen todas. Se guardan en la lista de fuentes de Word y en el `.bib`. [ADR-0031](adr/ADR-0031-gestor-de-referencias.md) |
| Símbolo | ✅ | ↔ | Insertar › Símbolo: los 30 más usados (los recientes primero) y Más símbolos, con trece subconjuntos de Unicode y el código hexadecimal. |
| Comentario | ✅ | ✗ | Revisar › Nuevo comentario (Ctrl+Alt+M), sobre la selección o la palabra del cursor, con el usuario del sistema como autor. En LaTeX no se guardan. |
| Nota al pie | ✅ | ↔ | Referencias › Nota al pie (Ctrl+Alt+F) y Nota al final (Ctrl+Alt+D): la llamada va en el cursor y se escribe su texto. |
| Formato del número de las notas | ✅ | ↔ | Referencias › Números de nota: 1, a, A, i, I o \*, †, ‡, §; el número inicial, y si la numeración sigue, vuelve a empezar en cada sección o en cada página, en todo el documento o solo en la sección. Cuenta como Word: sin reinicio, la nota lleva su orden en todo el documento. En LaTeX, `\thefootnote`, el contador `footnote` y `\notesperpage`, que pide compilar dos veces; allí solo las notas al pie. |
| Tabla de contenido | ✅ | ↔ | Referencias › Tabla de contenido (títulos 1 a 3, con relleno de puntos, páginas y vínculos) y Actualizar tabla. En Word es el campo TOC con su control, y solo se actualiza al pedirlo; en LaTeX va siempre al día. El menú del botón elige cuántos niveles (1 a 6) al insertarla y cambia los de las tablas que ya hay (el modificador \o; en LaTeX, tocdepth). Falta elegir el estilo de la tabla. |
| Tabla de ilustraciones | ✅ | ↔ | Referencias › Tabla de ilustraciones: una por cada clase de leyenda del documento (figuras, tablas...), con sus páginas. En Word es el campo TOC \c; en LaTeX, `\listoffigures` y `\listoftables`. |
| Índice alfabético | ✅ | ↔ | Referencias › Marcar entrada (Alt+Mayús+X): término, subentrada, página en negrita o cursiva, o un envío a otro término; Marcar todas marca la primera vez de cada párrafo. Insertar índice pone las entradas en orden, con sus páginas y en las columnas de su sección, y Actualizar tabla las pone al día. En Word son los campos XE e INDEX; en LaTeX, `\index` y `\printindex`, que piden pasar makeindex (latexmk lo hace solo). Un índice con opciones que TeXSync no compone (intervalos de páginas, varios índices) se queda como estaba. Faltan elegir las columnas y el formato al insertarlo. |
| Fecha y hora | ✅ | · | Insertar › Fecha y hora: 18 formatos con la fecha de hoy en el idioma del sistema; como texto o como campo DATE que Word pone al día al abrir. |
| Letra capital, WordArt, SmartArt y gráficos | ✅ | → | Insertar › Letra capital (en texto o en margen, de tres líneas; Ninguna la devuelve a su párrafo): la letra va en su párrafo con `framePr dropCap`, como Word, y el texto la rodea. Insertar › WordArt ofrece estilos (relleno, contorno y degradado de las letras) con el texto seleccionado, y cambia el contorno, el degradado, el iluminado, la sombra, el reflejo, el bisel y la transformación (arco, onda, inclinación) del que esté seleccionado: se guardan como `w14:textOutline`, `w14:textFill`, `w14:glow`, `w14:shadow`, `w14:reflection`, `w14:props3d` y `a:prstTxWarp`, y los de un archivo se ven con ellos. Los gráficos se dibujan con los valores que guarda el archivo (columnas, barras, líneas, áreas, puntos, circular y anillo, con título, ejes y leyenda) y los SmartArt con las formas de su dibujo; los dos se mueven y cambian de tamaño y su parte se guarda tal cual. Insertar › Gráfico crea uno (columnas, barras, líneas, áreas, circular, anillo o dispersión) con los datos de ejemplo de Word y su hoja de datos de Excel incrustada; Editar datos (o doble clic) cambia sus categorías, series, valores, título, clase, apilado y leyenda: en uno del archivo se reescriben solo sus datos, series y título, con el resto de su formato, y su hoja de datos se rehace con los datos nuevos. Editar texto (o doble clic) en un SmartArt cambia el de cada elemento, en sus datos (`dgm:dataModel`) y en su dibujo (`dsp:drawing`), con su formato; el de una forma cuyo texto no sale de sus elementos no se toca. En las listas y procesos de un nivel (una forma por elemento) también se añaden y se quitan elementos: los nuevos copian el último, con sus puntos, presentaciones y flechas, y las formas se recolocan en el marco; Word vuelve a colocarlas al abrirlo. En LaTeX los gráficos van como imagen a 300 puntos por pulgada, los SmartArt como dibujo de TikZ y el WordArt recto, sin transformación. Faltan crear SmartArt nuevos (piden las definiciones de diseño de Word) y añadir o quitar elementos en los de varios niveles. |

## Tablas

| Función | Estado | LaTeX | Nota |
| --- | --- | --- | --- |
| Escribir y dar formato al texto de las celdas | ✅ | ↔ | |
| Insertar tabla | ✅ | ↔ | |
| Insertar y eliminar filas y columnas | ✅ | ↔ | |
| Combinar y dividir celdas | ✅ | ↔ | |
| Alineación en la celda (las nueve posiciones) | ✅ | → | |
| Sombreado y bordes de celdas | ✅ | ↔ | |
| Estilos de tabla (galería) | ✅ | ↔ | Ocho diseños propios con sus opciones (encabezado, totales, bandas, primera columna), aplicados como formato de las celdas: se ven igual en Word y en LaTeX. |
| Arrastrar el ancho de columnas y el alto de filas | ✅ | → | La columna de al lado cede lo que gana la arrastrada, como en Word. El alto de fila llega a Word y a LaTeX (`\\[N pt]`), pero no se lee de un `.tex`. |
| Repetir la fila de encabezado, ordenar y fórmulas | ✅ | ↔ | Disposición de tabla › Datos. Repetir filas de título: se ven arriba de cada página por la que sigue la tabla y se guardan en Word (w:tblHeader) y en LaTeX (`\endhead` de longtable). Ordenar por una columna, como números si todas lo son, dejando arriba el encabezado. Fórmula: suma, promedio, mínimo, máximo, contar y producto de las celdas de arriba, abajo o a los lados, con formato de número; va como el campo de Word, que Word recalcula con F9. |

## Orden propuesto

1. ~~Documento nuevo en blanco~~ (hecho).
2. ~~Menú contextual, pegar con formato y selección con doble y triple clic~~ (hecho).
3. ~~Ortografía y autocorrección~~ (hecho).
4. ~~Color de fuente, resaltado, tachado, subíndice, superíndice, copiar formato y borrar formato~~ (hecho).
5. ~~Exportar a PDF e imprimir~~ (hecho).
6. ~~Vínculos, comentarios, notas al pie y tabla de contenido~~ (hecho).
7. ~~Columnas, regla, marcas de formato y control de cambios completo~~ (hecho).
8. ~~Citas y bibliografía con estilos, fuentes importadas y por DOI~~ (hecho).
9. ~~Marcadores y referencias cruzadas~~ (hecho).
10. ~~Documentos recientes y autoguardado~~ (hecho).
11. ~~Estilos de tabla y redimensionar columnas y filas~~ (hecho).
12. ~~Sombreado y bordes de párrafo~~ (hecho).
