# Referencia: la cinta de opciones de Word

Inventario de la cinta de Word (Microsoft 365, diciembre de 2026), observado en la aplicación para replicar su organización en TeXSync. Para cada control se indica su estado:

- ✅ Ya existe en TeXSync.
- 🟡 El modelo ya lo admite: solo falta la interfaz.
- ⬜ Hace falta ampliar el modelo, el lector o el escritor.

Los nombres se dan en español, como en Word en español. Los iconos de TeXSync son de Material Symbols, no los de Office.

## Estructura general

- **Barra de título**: guardado automático, Guardar, Deshacer y Rehacer (con menú de historial), "Personalizar barra de acceso rápido", nombre del documento, búsqueda, cuenta y botones de ventana.
- **Pestañas**: Archivo · Inicio · Insertar · Diseño · Disposición · Referencias · Correspondencia · Revisar · Vista · Ayuda. A la derecha: Comentarios, Edición (Edición / Revisión / Vista) y Compartir.
- **Grupos**: cada pestaña tiene grupos con su nombre debajo. Algunos grupos tienen en la esquina inferior derecha un **iniciador de cuadro de diálogo** (↘) que abre una ventana con todas las opciones del grupo.
- **Controles**: hay botones grandes (icono de 32 px más texto, a veces con ▾ debajo), botones pequeños (icono de 16 px, con o sin texto), botones divididos (la acción a la izquierda y ▾ con opciones a la derecha), listas desplegables y galerías con botón "Más" (▾) que las abre en una ventana flotante.
- **Barra de estado**: Página X de Y · N palabras · idioma · accesibilidad | Concentración · modos de vista (Lectura, Diseño de impresión, Web) · zoom (− barra +) · porcentaje.
- **Contraer la cinta**: el botón ˅ en la esquina inferior derecha.

## Archivo (Backstage)

Ocupa toda la ventana, con un menú lateral:

- ← Volver.
- Inicio (plantillas y documentos recientes).
- Nuevo · Abrir · Compartir.
- Información · Guardar · Guardar como · Imprimir · Exportar · Cerrar.
- Abajo: Cuenta · Opciones.

| Elemento | Estado |
| --- | --- |
| Abrir, Guardar, Guardar como | ✅ (botones en la pestaña) |
| Vista Backstage a pantalla completa | 🟡 |
| Nuevo (documento en blanco) | ⬜ crear un paquete .docx mínimo |
| Imprimir / Exportar a PDF | ⬜ fase de PDF |
| Cerrar | 🟡 |

## Inicio

### Portapapeles ↘ (panel de portapapeles)

| Control | Detalle | Estado |
| --- | --- | --- |
| Pegar (grande, dividido) | ▾ Opciones de pegado: mantener formato de origen, combinar formato, solo texto; Pegado especial…; Establecer pegado predeterminado… | ✅ pegar texto · ⬜ pegar con formato |
| Cortar, Copiar | | ✅ |
| Copiar formato | Copia el formato de la selección y lo aplica a la siguiente | 🟡 |

### Fuente ↘ (cuadro Fuente)

| Control | Detalle | Estado |
| --- | --- | --- |
| Tipo de letra | Lista con temas (+Cuerpo, +Títulos), recientes y todas | ✅ (sin las del tema) |
| Tamaño | 8–72 y valor libre | ✅ |
| Aumentar / Disminuir tamaño (A^ / Aˇ) | Pasa al tamaño siguiente de la lista | 🟡 |
| Cambiar mayúsculas y minúsculas (Aa ▾) | Tipo oración · minúsculas · MAYÚSCULAS · Poner En Mayúsculas Cada Palabra · tIPO iNVERSO | 🟡 (cambia el texto) |
| Borrar todo el formato | | 🟡 |
| Negrita, Cursiva | | ✅ |
| Subrayado (dividido) | ▾ simple, doble, grueso, punteado, guiones, punto-guion, ondulado…; Ninguno; Más subrayados…; Color de subrayado › | ✅ simple · ⬜ tipos |
| Tachado · Subíndice · Superíndice | | ⬜ RunFormat |
| Efectos de texto (A ▾) | Galería de 15 efectos; Contorno ›, Sombra ›, Reflejo ›, Iluminado ›, Estilos de número ›, Ligaduras ›, Conjuntos estilísticos › | ⬜ |
| Color de resaltado (dividido) | 15 colores en cuadrícula; Sin color; Detener resaltado | ⬜ RunFormat |
| Color de fuente (dividido) | Automático; Colores del tema (10 × 6 tonos); Colores estándar (10); Más colores…; Degradado › | ⬜ RunFormat |

**Cuadro Fuente**, con las pestañas Fuente y Avanzado:

- Fuente, estilo y tamaño, cada uno en una lista con su cuadro de texto.
- Color de fuente, estilo de subrayado y color de subrayado.
- Efectos: tachado, doble tachado, superíndice, subíndice, versalitas, mayúsculas y oculto.
- Vista previa.
- Botones: Establecer como predeterminado, Efectos de texto…, Aceptar y Cancelar.

### Párrafo ↘ (cuadro Párrafo)

| Control | Detalle | Estado |
| --- | --- | --- |
| Viñetas (dividido) | Biblioteca de viñetas (Ninguna, ●, ○, ■, ❖, ➤, ✓); Cambiar nivel de lista ›; Definir nueva viñeta… | ⬜ numeración (w:numPr) |
| Numeración (dividido) | Biblioteca: Ninguna, 1. 2. 3., 1) 2) 3), I. II. III., A. B. C., a) b) c), a. b. c., i. ii. iii.; Cambiar nivel ›; Definir nuevo formato…; Establecer valor… | ⬜ |
| Lista multinivel | | ⬜ |
| Disminuir / Aumentar sangría | | ⬜ sangrías en el modelo |
| Ordenar (A↓Z) | | ⬜ |
| Mostrar todo (¶) | Marcas de formato | 🟡 (solo vista) |
| Alinear izquierda, centrar, derecha, justificar | | ✅ |
| Interlineado y espaciado (▾) | 1,0 · 1,15 · 1,5 · 2,0 · 2,5 · 3,0; Opciones de interlineado…; Agregar espacio antes del párrafo; Quitar espacio después del párrafo | ⬜ espaciado directo del párrafo |
| Sombreado (dividido) | Paleta de colores | ⬜ |
| Bordes (dividido) | Inferior, Superior, Izquierdo, Derecho, Sin borde, Todos, Exteriores, Interiores, Horizontal interior, Vertical interior, Diagonales; Línea horizontal; Dibujar tabla; Ver cuadrícula; Bordes y sombreado… | ⬜ (los bordes de tabla ya existen) |

**Cuadro Párrafo**, con las pestañas Sangría y espacio, y Líneas y saltos de página:

- General: alineación, nivel de esquema y "Contraído de forma predeterminada".
- Sangría: izquierda, derecha y especial (primera línea o francesa) con su medida. Sangrías simétricas.
- Espaciado: anterior y posterior en puntos; interlineado (sencillo, 1,5, doble, mínimo, exacto o múltiple) y su valor. "No agregar espacio entre párrafos del mismo estilo".
- Vista previa.
- Botones: Tabulaciones…, Establecer como predeterminado, Aceptar y Cancelar.

### Estilos ↘ (panel Estilos)

| Control | Detalle | Estado |
| --- | --- | --- |
| Galería en línea | Normal, Sin espaciado, Título 1, Título 2, Título, Subtítulo, Énfasis sutil… | ✅ |
| Más (▾) | Abre la galería entera; Crear un estilo, Borrar formato, Aplicar estilos… | 🟡 |

### Edición

| Control | Detalle | Estado |
| --- | --- | --- |
| Buscar (dividido) | Buscar (panel de navegación), Búsqueda avanzada…, Ir a… | ⬜ búsqueda en el modelo |
| Reemplazar | Cuadro Buscar y reemplazar | ⬜ |
| Seleccionar ▾ | Seleccionar todo; Seleccionar objetos; Seleccionar texto con formato similar; Panel de selección… | ✅ seleccionar todo (Ctrl+A) · 🟡 en la cinta |

Le siguen los grupos **Voz** (Dictar), **Editor** y **Complementos**, que dependen de servicios en línea y quedan fuera de TeXSync.

## Insertar

- **Páginas:**
  - Portada ▾ ⬜.
  - Página en blanco ⬜.
  - Salto de página 🟡 (el modelo ya representa `\f`).
- **Tablas:** Tabla ▾ ⬜.
  - El desplegable tiene una cuadrícula de 10 × 8 para elegir el tamaño.
  - Debajo: Insertar tabla…, Dibujar tabla, Convertir texto en tabla…, Hoja de cálculo de Excel y Tablas rápidas ›.
- **Ilustraciones:** Imágenes ▾ (✅ desde archivo), Formas ▾, Iconos, Modelos 3D, SmartArt, Gráfico y Captura ▾ (todos ⬜).
- **Multimedia:** Vídeos en línea (fuera de alcance).
- **Vínculos:** Vínculo ▾, Marcador y Referencia cruzada (todos ⬜).
- **Comentarios:** Comentario ⬜.
- **Encabezado y pie de página:**
  - Encabezado ▾ y Pie de página ▾ ⬜. Su galería incluye En blanco, En blanco (tres columnas), Austin, Con bandas, Faceta… Debajo: Editar encabezado, Quitar encabezado y Guardar selección en la galería.
  - Número de página ▾ ⬜: Principio de página ›, Final de página ›, Márgenes ›, Posición actual ›, Formato de números…, Quitar números.
- **Texto:** Cuadro de texto ▾, Elementos rápidos ▾, WordArt ▾, Letra capital ▾, Línea de firma ▾, Fecha y hora y Objeto ▾ (todos ⬜).
- **Símbolos:** Ecuación ▾ y Símbolo ▾ (ambos ⬜).

## Diseño

- **Formato del documento:**
  - Temas ▾ y la galería de conjuntos de estilos (unas 16 miniaturas, con Más ▾).
  - Colores ▾, Fuentes ▾, Espaciado entre párrafos ▾, Efectos ▾ y Establecer como predeterminado.
  - Todo ⬜: requiere el tema del documento (`theme1.xml`).
- **Fondo de página:** Marca de agua ▾, Color de página ▾ y Bordes de página (todos ⬜).

## Disposición

- **Configurar página ↘** (cuadro Configurar página, con las pestañas Márgenes, Papel y Diseño):
  - Márgenes ▾ 🟡. Ajustes predefinidos con sus medidas: Normal (2,54 cm o 1 pulgada por lado), Estrecho (0,5"), Moderado (1" y 0,75"), Ancho (1" y 2"), Reflejado y Office 2003 (1" y 1,25"). Al final, Márgenes personalizados…
  - Orientación ▾ 🟡: Vertical y Horizontal.
  - Tamaño ▾ 🟡: Carta, Oficio, A4, A5, Ejecutivo… y Más tamaños de papel…
  - Columnas ▾ ⬜.
  - Saltos ▾:
    - Saltos de página: Página 🟡, Columna 🟡 (`\v`) y Ajuste de texto ⬜.
    - Saltos de sección: Página siguiente, Continua, Página par y Página impar. Todos ⬜, porque falta crear un `w:sectPr` nuevo.
  - Números de línea ▾ y Guiones ▾ ⬜.
  - El cuadro: márgenes (superior, inferior, izquierdo, derecho, encuadernación y su posición), orientación, varias páginas, vista previa y "Aplicar a".
- **Párrafo ↘:** sangría izquierda y derecha, espaciado antes y después ⬜.
- **Organizar:** Posición ▾, Ajustar texto ▾, Traer adelante ▾, Enviar atrás ▾, Panel de selección, Alinear ▾, Agrupar ▾ y Girar ▾. Todos ⬜, aunque las imágenes flotantes ya se leen.

## Referencias

- **Tabla de contenido:** Tabla de contenido ▾, Agregar texto ▾ y Actualizar tabla.
- **Notas al pie ↘:** Insertar nota al pie, Insertar nota final, Siguiente nota al pie ▾ y Mostrar notas.
- **Citas y bibliografía:** Insertar cita ▾, Administrar fuentes, Estilo (APA ▾), Bibliografía ▾ y Cambiar proveedor.
- **Títulos:** Insertar título, Insertar tabla de ilustraciones, Actualizar tabla y Referencia cruzada.
- **Índice:** Marcar entrada, Insertar índice y Actualizar índice.
- **Tabla de autoridades:** Marcar cita, Insertar tabla de autoridades y Actualizar tabla.

Todo ⬜. Se relaciona con el puente a LaTeX (`\tableofcontents`, `\cite`, `\caption`).

## Correspondencia

Sobres, Etiquetas, Iniciar combinación ▾, Seleccionar destinatarios ▾, Editar lista, Campos de combinación, Vista previa y Finalizar y combinar. Fuera de alcance por ahora.

## Revisar

- **Revisión:** Editor, Ortografía y gramática ▾, Sinónimos y Contar palabras.
- **Voz:** Leer en voz alta.
- **Accesibilidad:** Comprobar accesibilidad ▾.
- **Idioma:** Traducir ▾ e Idioma ▾.
- **Comentarios:** Nuevo comentario, Eliminar ▾, Anterior, Siguiente y Mostrar comentarios.
- **Seguimiento ↘:** Control de cambios ▾, Todas las marcas ▾, Mostrar marcas ▾ y Panel de revisiones ▾.
- **Cambios:** Aceptar ▾, Rechazar ▾, Anterior y Siguiente.
- **Comparar:** Comparar ▾.
- **Proteger:** Bloquear autores y Restringir edición.
- **Entrada de lápiz:** Ocultar entrada de lápiz.

Estado: Contar palabras 🟡 (la barra de estado ya cuenta). Aceptar y Rechazar 🟡: los cambios controlados ya son envoltorios (`Wrapper.Insertion`/`Deletion`), así que aceptar o rechazar es quitar el envoltorio o el contenido. El resto ⬜.

## Vista

- **Vistas:** Modo de lectura, Diseño de impresión (✅ el único modo actual), Diseño web, Esquema y Borrador.
- **Inmersivo:** Concentración y Lector inmersivo.
- **Movimiento de página:** Vertical (✅) y En paralelo.
- **Mostrar:** Regla, Líneas de cuadrícula y Panel de navegación.
- **Zoom:** Zoom (cuadro de diálogo), 100 %, Una página, Varias páginas y Ancho de página. Todos 🟡.
- **Ventana:** Nueva ventana, Organizar todo, Dividir, Ver en paralelo, Desplazamiento sincrónico, Restablecer posición y Cambiar ventanas ▾.
- **Macros** y **SharePoint**: fuera de alcance.

En TeXSync, además, el grupo **Tema** con los cinco temas de la interfaz. En Office, el tema se elige en Archivo › Cuenta.

## Ayuda

Ayuda, Contactar con soporte, Comentarios, Mostrar aprendizaje y Obtener la aplicación móvil. Fuera de alcance, salvo un "Acerca de".

## Orden propuesto

1. **Solo interfaz (🟡):**
   - Backstage de Archivo.
   - Aumentar y disminuir tamaño.
   - Cambiar mayúsculas y minúsculas.
   - Borrar formato.
   - Copiar formato.
   - Seleccionar ▾.
   - Salto de página.
   - Márgenes, Orientación y Tamaño.
   - Zoom en Vista y en la barra de estado.
   - Aceptar y rechazar cambios.
2. **Formato de carácter:** color de fuente, resaltado, tachado, subíndice y superíndice. Con ellos se completa el cuadro Fuente.
3. **Formato de párrafo:** sangrías, espaciado e interlineado. Con ellos se completa el cuadro Párrafo.
4. **Listas:** viñetas y numeración (`w:numPr` y `numbering.xml`).
5. **Insertar tabla**, encabezados y pies editables, y buscar y reemplazar.
