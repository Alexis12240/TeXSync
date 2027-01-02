# ADR-0057: Paginar solo lo que cambia

- **Estado:** Vigente. Amplía la [ADR-0021](ADR-0021-edicion-sobre-la-pagina.md).
- **Fecha:** 2027-01-02

## Contexto

Al escribir solo se maquetaba el bloque que cambiaba, pero se volvían a colocar todos los demás y salían páginas nuevas de principio a fin. En un documento de 312 páginas con tablas, cada letra costaba 35 ms en el editor y 21 MB de memoria.

## Decisión

1. **Cada página apunta cómo iba todo al llegar a su primer bloque** (`PageLayout.Mark`): sección, altura, espacio pendiente, numeración de líneas. La caché guarda la última paginación con sus marcas (`Trace`).
2. **Se empieza por la última marca anterior al primer cambio.** Cuenta como cambio otro bloque u otros números de lista o de nota. También se recuerda hasta qué bloque se miró antes de cada marca, porque un título mira lo que lo sigue.
3. **Se termina en cuanto todo vuelve a ir como la otra vez** después del último cambio: las páginas que quedan son las mismas. Hace falta que haya los mismos bloques, porque lo colocado lleva el número del suyo.
4. **Una página que no cambia es el mismo objeto `LaidOutPage`.** Quien la enseña no la vuelve a dibujar, y el editor guarda con ella sus líneas.
5. **El resultado es el mismo que paginar de cero.** `IncrementalPaginationTests` edita al azar y compara las dos cosas tras cada paso. Lo que se añada a la colocación y dependa de páginas anteriores tiene que ir en la marca, o impedir que se ponga.

## Límites

- Se pagina entero en las presentaciones y con objetos que se colocan antes que su párrafo, notas al final o notas que se numeran de nuevo en cada página.
- No se ponen marcas donde hay columnas, objetos que apartan el texto, notas al pie, letra capital o una alineación vertical de página.
- Partir o juntar párrafos vuelve a colocar desde ese punto hasta el final.
- La caché guarda el último documento paginado aunque ya no se use.
