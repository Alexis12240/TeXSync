# ADR-0034: Abrir un PDF como documento

- **Estado:** Vigente. Amplía la [ADR-0028](ADR-0028-figuras-en-pdf-con-pdfium.md) y la [ADR-0030](ADR-0030-exportar-a-pdf-e-imprimir.md). Lo que el propio archivo declara, si es de fiar, manda sobre lo que aquí se deduce ([ADR-0045](ADR-0045-lo-que-el-pdf-declara.md)).
- **Fecha:** 2026-12-22

## Contexto

TeXSync exportaba a PDF, pero no lo abría. Un PDF no guarda párrafos, títulos ni tablas: guarda letras y trazos en un sitio de la página. Para editarlo como los demás documentos hay que deducir esa estructura.

## Decisión

1. **El PDF se convierte en un documento del modelo**, y desde ahí se edita y se guarda en Word, PowerPoint o LaTeX. No se edita el PDF en su sitio.
2. **El PDF original no se sobrescribe.** El documento se abre sin archivo propio, así que Guardar pregunta dónde. El PDF sí queda en los recientes.
3. **`TeXSync.Pdfium`** es la única entrada a PDFium: tiene los binarios, las llamadas nativas y el cerrojo. Lo usan `Rendering` para dibujar figuras y `TeXSync.Formats.Pdf` para leer. Con PDFium en los dos módulos habría dos cerrojos, y PDFium no admite dos hilos a la vez.
4. **Cómo se deduce** (`TeXSync.Formats.Pdf`):

   | Del PDF | Al documento |
   | --- | --- |
   | Letras a la misma altura, con sus huecos | Renglones; las más pequeñas y movidas, índices y exponentes |
   | Pasillo en blanco con frases a los dos lados | Columnas, que se leen una tras otra; si son dos iguales, una sección de dos columnas |
   | Renglones a la misma distancia que llegan al borde | Un párrafo, también si sigue en otra columna o página; la palabra partida se une |
   | Letra mayor que la normal, o renglón corto en negrita | Título; su nivel sale de su tamaño y, a igual tamaño, de su número (2.1) |
   | Viñeta, o números que siguen la cuenta | Lista, con el nivel de su sangría |
   | Rayas con texto en columnas, o renglones alineados | Tabla, con las rayas, los fondos y el encabezado repetido que tenga; si sigue en otra página, es una sola |
   | Dos huecos vecinos de una tabla sin raya entre ellos | Una celda combinada, a lo ancho o a lo alto |
   | Tabla que empieza página con las rayas verticales de la anterior | La misma tabla, sin repetir ninguna fila que el original no repita |
   | Entradas que acaban en un número de página tras unos puntos | Tabla de contenido, que se puede actualizar |
   | Blanco entre bloques | Espacio antes o después: el más corriente va al estilo y lo demás, al párrafo |
   | Página que empieza habiendo sitio en la anterior | Salto de página |
   | Página en blanco en medio | Página en blanco |
   | Imagen de un solo píxel | Raya o fondo de su color: no es una figura |
   | Páginas verticales y apaisadas | Secciones |
   | Rectángulo de color que ciñe unas palabras | Resaltado |
   | Barra de color o recuadro más ancho que su texto | Fondo y bordes de sus párrafos, que siguen siendo texto corriente; el aire del rectángulo es la separación de los bordes |
   | Tabla hecha con un rectángulo por celda | Tabla, como si fueran rayas |
   | Lista con una raya debajo de cada fila | Tabla, también la primera fila, que no tiene raya encima |
   | Foto entera | Imagen con sus propios píxeles: el JPEG tal cual o un PNG con su transparencia |
   | Dibujos, fotos recortadas y gráficas con rótulos girados | Figura: ese trozo de página como PDF, sin perder nitidez |
   | Imagen con texto al lado, como un logotipo o un código QR | Imagen anclada a ese texto, que la rodea; las demás van en su propio renglón |
   | Fórmula en su propio renglón | Ecuación, si se reconocen todas sus letras y rayas; si no, figura |
   | Letra de las que solo se usan en fórmulas, dentro de un párrafo | Ecuación en el texto, con los signos, números, índices y funciones pegados a ella; si algo no se lee con seguridad, texto. Los paréntesis y la puntuación de alrededor son del texto |
   | Texto, raya o logotipo que se repite en el margen a la misma altura en al menos una cuarta parte de las páginas, número de página | Encabezado y pie, con el número como campo; no salen en la portada si no los tenía |
   | Palabras más corrientes | Idioma del texto (español o inglés), para el corrector |
   | Renglón todo en letra de máquina, en un texto que no va en ella | Un párrafo por renglón de código, con sus huecos en espacios |
   | Código con números de línea a su izquierda, o en un recuadro propio | Lo mismo, con los números como lista y un solo recuadro alrededor: con fondo, con marco o con las dos cosas |
   | Letras de un código más separadas de lo suyo, como las pone `listings` | El espacio entre caracteres que las abre, no espacios de más |
   | Recuadro con una banda de título, o con listas, tablas o fórmulas dentro | Tabla de una columna: una fila para el título y otra para lo demás, que se lee como el resto de la página |
   | Cuadrado de color detrás del número de un apartado | Resaltado de ese número |
   | Dibujo con flechas, cuadros de colores o ejes, con sus rótulos y títulos | Una sola figura; los que comparten pie van juntos |
   | Matriz, función a trozos, flecha con texto, fórmula recuadrada | Ecuación con `bmatrix`, `cases`, `\xrightarrow` o `\boxed`, también con fracciones y sumatorios dentro |
   | Fórmula de varios renglones | Ecuación con `aligned`, alineada por el signo igual si cae en el mismo sitio, o con `gathered`; con un número en cada renglón, figura |
   | Lo que cae fuera de la página, o en blanco sobre el papel | Nada: en el PDF no se ve |
   | Márgenes que se cambian de lado en las páginas pares | Márgenes simétricos |
   | Página escaneada o sin texto legible | Una figura de la página entera |

   La letra es la del PDF si está en el equipo, por su nombre: la app le da a `Formats.Pdf` las de Windows, las de Office y las que lleva TeXSync. Un PDF solo trae las letras que usa, así que las suyas no sirven para seguir escribiendo. Si falta, se usa la que más se parece por el ancho de cada signo, ensanchada o estrechada en el tanto por ciento que quede, y la app dice cuál falta. No se incluye ninguna letra de Microsoft.

5. **El tipo lo dice el programa que hizo el PDF** (Beamer, PowerPoint, Impress, Keynote, Google Slides), no la forma de la página ([ADR-0033](ADR-0033-articulos-y-presentaciones.md)). TeXSync firma las presentaciones que exporta para reconocerlas. De una diapositiva de Beamer por pasos se toma solo el último.
6. **El texto se dibuja sin ligaduras** (ti, fi), como Word si no se piden. Además, en el PDF exportado no se podían buscar, copiar ni volver a leer.
7. **Al justificar solo se ensanchan los espacios.** Avalonia también abría hueco tras los guiones y las barras («km/ h»).
8. **Sin modo de compatibilidad con Word 2010.** Word 2013 encoge hasta un 25 % los espacios de un renglón justificado si así cabe otra palabra, y con eso cambia de sitio todo lo que sigue. Ningún ajuste de compatibilidad de los probados lo evita salvo ese modo, que quita funciones. Sí lo evita la justificación baja (`lowKashida`, «Justificar (baja)») en un párrafo con sangría derecha, aunque sea de 0,05 puntos; sin la sangría, no. Se escribe así solo si el original nunca encoge sus espacios: los de LaTeX sí lo hacen, y con ella quedan peor.
9. **Las páginas con el texto más ancho que las demás llevan su propia sección**, con sus márgenes: con los de las otras no caben.

10. **La altura de una ecuación la da quien la dibuja** (`PdfFonts.FormulaHeight`): sin ella, el espacio que la rodea se calcula mal y todo lo que sigue se mueve. `Formats.Pdf` no conoce `Rendering`, así que la app se lo pasa como la medida de las letras.
11. **Los signos grandes de TeX se leen por su código.** Los PDF de LaTeX no dicen qué son los trozos de un corchete alto ni las rayas de una flecha; su sitio en esas letras es siempre el mismo (`TeXSymbols`), y `SymbolJoiner` los junta.
12. **El control de viudas se quita si el original deja un renglón suelto** al final o al principio de una página, como LaTeX: con él, Word pasa ese párrafo a la siguiente y se corre todo lo demás. Los demás documentos lo conservan.
13. **El espacio sobre una raya va detrás del texto de arriba.** Word acorta el borde de un párrafo cuyo espacio anterior toca una figura con texto alrededor.
14. **Cada ecuación lleva su alto como interlineado mínimo.** Word no le deja aire arriba ni abajo; TeXSync sí, salvo que tenga ese mínimo. Así mide lo mismo en los dos y el aire lo pone el espacio de los párrafos. Word pone encima todo lo que falte para el mínimo, así que no puede incluir aire: la dejaría pegada a lo de abajo.
15. **El margen de abajo deja algo menos de medio renglón libre**, para que el último de una página llena quepa en Word, donde lo anterior puede haber bajado dos o tres puntos.
16. **En una tabla sin rayas a los lados, el blanco separa las columnas que no tienen raya**, si cruza todos sus renglones: las de LaTeX suelen llevar solo la que aparta los nombres.
17. **El ancho de un renglón con fórmulas se calcula con la letra de Word.** Word las pone siempre en Cambria Math, con cifras y paréntesis más anchos que los de TeX, y sus huecos no son espacios. Contados como espacios, algunos párrafos salían del margen y un documento de 51 páginas ocupaba 52 en Word.

## Consecuencias

- El resultado se parece al original, pero no es idéntico: conviene revisarlo. La app lo avisa al abrirlo.
- El programa que hizo el PDF puede no estar escrito; entonces una presentación se abre como artículo, y «A presentación» la convierte.

## Límites

- Las fórmulas con un paréntesis, una llave o una flecha dibujados con trazos y no con letras quedan como figura: leídas, les faltaría esa parte. Las de un título o de una nota quedan como texto, porque saldrían con el tamaño del párrafo.
- De un PDF de LaTeX se dice que lo es, por el programa que lo firma o por sus letras de fórmula, y cuántos dibujos hechos en él, como los de TikZ, quedan como imagen. No se vuelven a escribir en TikZ.
- Las esquinas redondeadas de un recuadro quedan rectas: ni las tablas ni los párrafos de Word las tienen.
- Los números de un código quedan dentro de su recuadro, aunque en el original vayan fuera.
- La negrita de un código en Latin Modern Mono se guarda, pero TeXSync no lleva esa letra en negrita y se ve normal.
- Los rótulos de un dibujo son parte de la figura y no se editan como texto.
- Un signo que no está en la letra del texto, como «≥» en Latin Modern Roman, sale con otra del equipo.
- No hay reconocimiento de texto (OCR) en páginas escaneadas.
- En una tabla sin rayas verticales no se sabe qué celdas están combinadas: cada texto queda en la columna en la que cae.
- Las notas al pie quedan como párrafos al final de su página.
- Un PDF de LaTeX con Computer Modern o Latin Modern conserva su letra, y los renglones se cortan donde en el original mientras no se editen. Con otras, la letra es la de Office que más se parece y los cortes pueden cambiar.
- Hay un encabezado y un pie por sección. Si cambian con cada capítulo, queda el más repetido.
- En un libro cuya numeración da saltos, el pie repite el número de una página en lugar de contarlas.
- Un texto en tres columnas, o en dos de distinto ancho, queda en una.
- En una presentación, las viñetas que el tema dibuja como imagen se pierden, y con ellas la lista.
- Un PDF con contraseña no se abre.
