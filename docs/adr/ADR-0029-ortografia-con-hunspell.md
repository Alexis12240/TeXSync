# ADR-0029: Ortografía con diccionarios Hunspell y un lector propio

- **Estado:** Vigente. Añade el módulo `TeXSync.Spelling`.
- **Fecha:** 2026-12-20

## Contexto

Word revisa la ortografía mientras se escribe. Los diccionarios libres de calidad son los de Hunspell, que usan LibreOffice y Firefox. Las bibliotecas que los leen son código nativo (Hunspell, en C++) o un paquete .NET más. TeXSync quiere ser ligero, todo nativo y sin dependencias que no hagan falta.

## Decisión

1. **Un módulo nuevo, `TeXSync.Spelling`, sin dependencias** (ni siquiera del modelo). Comprueba palabras sueltas, sugiere correcciones y separa las palabras de un texto.
2. **Lector propio de `.aff` y `.dic`.** No genera todas las formas. Quita prefijos y sufijos, con un segundo sufijo encadenado, hasta dar con una raíz que los admita. Entiende FLAG (carácter, UTF-8, long y num), condiciones, ICONV, NEEDAFFIX, ONLYINCOMPOUND, FORBIDDENWORD, KEEPCASE y NOSUGGEST. No hace palabras compuestas: las palabras con cifras se dan por buenas.
3. **Sugerencias por coste.** Las tildes olvidadas (MAP) cuestan menos que las confusiones del idioma (REP y, en español, s/z/c, b/v, ll/y, g/j y la h muda). Estas cuestan menos que una letra de más, de menos o cambiada. Se prueban hasta dos cambios.
4. **Diccionarios incluidos en el ensamblado:** `es_MX` (MPL 1.1, de su triple licencia GPL/LGPL/MPL) y `en_US` (SCOWL, permisiva), de los repositorios de LibreOffice. Se cargan la primera vez que se pide su idioma.
5. **El renderizado no conoce los diccionarios.** `DocumentView.FindMisspellings` es una función que da la app. La vista marca las faltas de cada párrafo, guardadas mientras el párrafo no cambie, y dibuja la línea ondulada. El menú contextual ofrece las sugerencias, Omitir todo y Agregar al diccionario. El diccionario personal es un archivo de texto en la carpeta de datos del usuario.

## Consecuencias

- La app crece unos 1,5 MB, el tamaño de los dos diccionarios.
- Otro idioma se añade copiando su `.aff` y su `.dic` y nombrándolo en `SpellChecker`.
- Las palabras compuestas, los diccionarios con reglas de compuestos (alemán, neerlandés...) y la gramática quedan fuera.
