# ADR-0039: Un LaTeX pequeño que crece con los documentos

- **Estado:** Vigente. Recupera, en otra forma, lo que decidió la [ADR-0016](ADR-0016-motor-latex-y-preparacion.md).
- **Fecha:** 2026-12-24

## Contexto

TeXSync lee y dibuja LaTeX sin compilarlo, pero solo LaTeX sabe con certeza si un documento compila y cómo queda su PDF. Una distribución completa ocupa varios GB y casi nadie la tiene.

## Decisión

1. **Se usa el LaTeX que ya haya en el equipo**, sin cambiarle nada si no se permite ([ADR-0042](ADR-0042-elegir-latex-y-sus-paquetes.md)).
2. **Si no hay, se descarga TinyTeX-1** (74 MB) de su publicación oficial, en una versión fija y comprobada con SHA-256. Lo ofrecen el instalador y la configuración. No se incluye en TeXSync: es una obra aparte, con licencia GPL.
3. **Los paquetes que falten se agregan al compilar**, con su gestor y desde un repositorio fijo. Un documento no puede pedir otro repositorio.
4. **Compilar no ejecuta otros programas**: siempre `-no-shell-escape`, en una carpeta temporal y con un tiempo límite.
5. **El revisor propio va primero** y es inmediato. LaTeX solo comprueba después, al dejar de escribir y si el revisor no ve errores; lo que diga sale en el mismo panel de Problemas, en español. Cuando los dos señalan la misma línea, se queda el del revisor, que trae arreglo.
6. **Los paquetes se ven y se quitan en Configuración, LaTeX.** Cada uno con lo que ocupa; al quitar uno se quitan también los que lo necesitan, y se avisa antes. No se puede quitar la base: lo que hace falta para compilar, y las letras que LaTeX no sabría pedir. Lo que un documento vuelva a pedir se agrega solo, así que quitar de más solo cuesta otra descarga.
7. **Las fuentes son las del equipo.** XeLaTeX y LuaLaTeX leen las de Windows, las instaladas solo para una persona y las que baja Office (`TexFonts`), donde están. TeXSync no incluye ninguna de Microsoft, por su licencia. Si falta una, el código exportado pide otra del mismo ancho y, si tampoco está, la de LaTeX.

## Consecuencias

- pdfLaTeX no puede leer las fuentes del sistema: usa las de sus paquetes.

- La primera compilación con un paquete nuevo necesita red.
- Los paquetes llegan por HTTPS y se comprueba su suma, pero no la firma de TeX Live: TinyTeX no trae GnuPG.
- TeX Live cambia de año en primavera: la versión fija de TinyTeX deja de recibir paquetes y hay que ponerla al día en `TexEngine`.
- LuaLaTeX no se comprueba mientras se escribe, porque puede ejecutar código; solo compila cuando se pide.
