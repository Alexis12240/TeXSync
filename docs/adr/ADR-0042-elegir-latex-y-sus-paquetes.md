# ADR-0042: Elegir el LaTeX y administrar sus paquetes

- **Estado:** Vigente. Amplía la [ADR-0039](ADR-0039-latex-pequeno.md).
- **Fecha:** 2026-12-27

## Contexto

TeXSync solo administraba los paquetes del LaTeX pequeño que él descarga. Quien ya tenía TinyTeX, TeX Live o MiKTeX no veía ninguno, y tampoco podía elegir con cuál compilar.

## Decisión

1. **Se detectan todos los LaTeX del equipo** (`TexEngine.Distributions`): el de TeXSync, los del `PATH` y los que están en su carpeta de siempre aunque no estén en el `PATH`.
2. **Se elige uno general y, si hace falta, otro por documento.** Lo de cada documento se guarda en los ajustes del equipo, no dentro del archivo: en otro equipo puede no haber el mismo. Si el elegido ya no está, vale el general y después el primero que haya. Con qué programa se compila (pdfLaTeX, XeLaTeX o LuaLaTeX) lo sigue diciendo el documento.
3. **Uno que no es de TeXSync se puede ver, pero no cambiar, hasta que se dé permiso.** Se da una vez por cada LaTeX y se puede retirar. Con permiso, también se agregan solos los paquetes que falten al compilar.
4. **Cada LaTeX se cambia con su propio gestor**: `tlmgr` (`LiveManager`) o `miktex packages` (`MiktexManager`). A los ajenos no se les cambia el repositorio ni se les borra nada propio; lo que TeXSync recuerda de ellos va en su carpeta.
5. **A MiKTeX se le pide que no agregue paquetes por su cuenta al compilar**: los agrega TeXSync, si tiene permiso, para poder decir cuáles.
6. **La conexión elige sola entre IPv6 e IPv4** (`Route`): las prueba casi a la vez, recuerda la que conectó y, si una descarga se detiene o va lenta, la sigue por la otra desde donde iba. También se puede fijar una. `tlmgr` descarga con curl, que ya hace lo primero; se le dice cuál usar solo si hay una fija. MiKTeX decide por su cuenta.

## Consecuencias

- MiKTeX no dice qué paquetes necesitan a otros: al quitar uno no se puede avisar de cuáles dejarían de funcionar.
- Un LaTeX instalado para todo el equipo puede estar en una carpeta protegida; entonces se explica y no se intenta.
- En los de TeX Live que no traen la lista de todos los paquetes, la primera vez se descarga (unos 20 MB) y se guarda.
- Los que vienen con Linux se usan, pero sus paquetes los lleva el sistema.
