# ADR-0022: Envoltorios editables y reparación al guardar

- **Estado:** Vigente. Amplía la [ADR-0020](ADR-0020-traductor-docx-hibrido.md).
- **Fecha:** 2026-12-07

## Contexto

Tras la ADR-0021, el 82,2 % del texto del corpus era editable. El resto estaba dentro de elementos que envuelven contenido sin ser contenido: hipervínculos, cambios controlados, campos, controles de contenido y etiquetas inteligentes, en párrafos, tablas, filas o celdas. Al conservarlos enteros, su texto quedaba de solo lectura. Además, 11 documentos del corpus traían errores de esquema de origen que el editor reproducía al guardar.

## Decisión

1. **`Node.Wrapper`.** Todo nodo puede pertenecer a un `Wrapper(Kind, Outer)`. Los hermanos consecutivos con el mismo envoltorio forman su contenido; los envoltorios anidados se encadenan con `Outer`. El envoltorio entra en la huella del nodo. Las ediciones copian el nodo plantilla, así que el texto nuevo hereda su envoltorio.
2. **Una sola ruta para todos los niveles.** El lector usa un `ReadWrapper` genérico para elementos en línea, bloques, filas y celdas. La cabecera del envoltorio (`w:sdtPr`, `w:smartTagPr`...) se copia sin tocar. El escritor agrupa hermanos por envoltorio con `WriteGrouped`. Si el contenido es el original sin cambios, el envoltorio se copia entero. Si no, se copian su apertura y su cierre y se escribe el contenido. Si una edición lo parte en dos, la copia recibe identificadores `w:id` nuevos.
3. **Marcas de texto como caracteres.** `w:tab`, `w:br` (de línea, página y columna), `w:cr`, `w:softHyphen` y `w:noBreakHyphen` son caracteres del texto (`\t`, `\n`, `\f`, `\v`, U+00AD, U+2011).
4. **Reparación al guardar.** `DocxRepair` corrige, con expresiones regulares sobre el texto de cada parte de `word/`, solo los elementos que incumplen el esquema:
   - desenvuelve `w:smartTag`;
   - pasa `jc start/end` de tablas a `left/right`;
   - quita el tipo `odd` de las referencias de encabezado;
   - corrige los valores fuera de rango;
   - añade las fechas obligatorias y la `w:tblGrid` ausente;
   - ordena los hijos de `w:style`;
   - hace únicos los identificadores VML;
   - une los `w:body` repetidos.

   Guardar sin cambios sigue dando el archivo original byte a byte. El banco de fidelidad compara las demás partes con el original reparado.
5. **Límite de anidación.** Las tablas anidadas a más de 24 niveles se conservan sin editar, para no desbordar la pila del hilo de interfaz.

## Consecuencias

- Texto editable medio del corpus: 82,2 % → 96,9 %. Tablas editables: 175 → 183. Los 117 documentos siguen sin pérdidas.
- Todos los documentos editados y guardados pasan el validador del SDK sin errores de esquema (antes 11 tenían de 1 a 10).
- Siguen sin poder editarse los cuadros de texto (`mc:AlternateContent`, VML), la anotación ruby y las tablas anidadas más allá de 24 niveles.
