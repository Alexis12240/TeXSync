# ADR-0032: Figuras EPS con un intérprete propio de PostScript

- **Estado:** Vigente. Completa la [ADR-0028](ADR-0028-figuras-en-pdf-con-pdfium.md).
- **Fecha:** 2026-12-21

## Contexto

Los artículos antiguos de LaTeX, y los de física aún hoy, traen las figuras en EPS: un programa de PostScript. En los 10 artículos de prueba hay 41, hechos con ROOT, HIGZ, JaxoDraw, Photoshop y dvips. Ninguno trae vista previa incrustada, así que solo se ven ejecutando el programa.

El intérprete de siempre, Ghostscript, es AGPL. El proyecto no admite dependencias AGPL, GPL ni propietarias: tiene que poder reproducirlo cualquiera sin licencias añadidas. Tampoco se usa el Ghostscript que tenga instalado el usuario: el resultado cambiaría de un equipo a otro.

## Decisión

1. **Intérprete propio** en `TeXSync.Rendering/PostScript`, sin dependencias nuevas. Cubre lo que generan estos programas:
   - el lenguaje: pilas, diccionarios, procedimientos, bucles, `stopped` y cadenas;
   - trayectos, trazos, rellenos y recortes;
   - color gris, RGB, CMYK, indexado y de separación;
   - texto e imágenes (`image`, `imagemask` y `colorimage`), con los filtros ASCIIHex, ASCII85, RunLength, Flate, LZW y JPEG.
2. **Fuentes:** las 35 estándar de PostScript se dibujan con las del sistema de métrica parecida: Helvetica con Arial o Liberation Sans, Times con Times New Roman y Courier con Courier New. Symbol se traduce a Unicode. Las fuentes de tipo 3 (las de mapa de bits de dvips) se dibujan ejecutando sus procedimientos.
3. **Seguridad:**
   - el programa es ajeno, así que no puede abrir archivos (`file`, `run` y `deletefile` dan error) ni salir a la red;
   - se detiene tras 40 millones de operaciones o 300 niveles de llamadas, y limita el tamaño de cadenas, matrices e imágenes;
   - un error detiene el programa, pero se queda lo ya dibujado, como en una impresora.
4. **Como el PDF:** el tamaño lo da la caja (`%%HiResBoundingBox` o `%%BoundingBox`), que lee `TeXSync.Formats.Latex` (`EpsSize`). La figura se dibuja al verse su página. A Word pasa como PNG y en LaTeX sigue el EPS. Si el programa no dibuja nada y el archivo trae una vista previa TIFF o WMF, se ve esa.

## Consecuencias

- Los 41 EPS de los artículos de prueba se dibujan, en 40 a 800 ms cada uno; el de dvips, con miles de caracteres de mapa de bits, en 2,5 s. Se dibujan una vez, al verse su página.
- No es un intérprete completo. Faltan:
  - los sombreados (`shfill`) y los patrones, que se ven grises;
  - `charpath`, que no añade el contorno del texto al trayecto;
  - las fuentes de tipo 1 incrustadas, que se dibujan con la fuente del sistema de su nombre.
- El texto puede cambiar un poco de ancho donde la fuente del sistema no tiene la métrica exacta de la original.
