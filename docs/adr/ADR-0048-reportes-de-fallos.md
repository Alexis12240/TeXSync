# ADR-0048: Reportes de fallos anónimos

- **Estado:** aceptada (2026-12-28). El buzón está en `https://texsync-buzon.texsync.workers.dev` y los issues van a un repositorio privado.
- **Contexto:** un fallo inesperado ya no cierra TeXSync y queda en `errores.txt`, pero solo en ese equipo. Quien hace TeXSync no se entera.

## Decisión

1. **Una lista cerrada de datos** (`FaultReport`): versión, Windows y procesador, clase de documento, clases del error y su código, nombres del código por donde pasó y si TeXSync se cerró. El **mensaje del error no se manda**, porque suele llevar rutas y nombres. La pila no se toma como texto, que trae las carpetas de quien compiló, sino método a método, y solo de bibliotecas conocidas. Añadir un dato exige tocar tres sitios: `FaultReport.Tell`, el buzón y la prueba que compara la lista.
2. **Se pregunta una vez**, al primer fallo y con el reporte a la vista. Con el sí, los siguientes salen solos; con el no, se borra lo que esperaba. «Ahora no» deja el fallo esperando y no se pregunta más por él, ni al volver a abrir ni en otra versión; solo por uno distinto. Un archivo dañado que TeXSync rechaza explicando la causa tampoco abre la pregunta. Se cambia en Configuración, Reportes, donde también se ve lo último que se envió.
3. **Un buzón** (`tools/buzon`, un Worker de Cloudflare en su plan gratuito) guarda la llave de GitHub y crea los issues. En la app no puede ir ninguna llave: cualquiera la sacaría del ejecutable.
4. **Los repetidos se juntan.** Cada fallo tiene un identificador hecho con su error y los tres sitios de TeXSync más cercanos. Un equipo lo manda una vez por versión y no más de 10 al día; el buzón abre un solo issue y va sumando versiones y sistemas. Si estaba cerrado y vuelve en una versión posterior, lo reabre.
5. **Contar un problema** (`ReportDialog`) es lo único con texto de la persona. Se le quitan rutas, correos y los nombres de usuario y de equipo, y se enseña el resultado antes de enviarlo.

## Descartado

- **Abrir GitHub en el navegador con el reporte escrito:** no necesita buzón, pero sale con la cuenta de la persona, a la vista de todos, y quien no tiene cuenta no puede.

## Límites

- El buzón ve la dirección de Internet de quien envía, como cualquier sitio. La usa en la memoria para el tope diario y no la guarda ni la pone en el issue.
- A la dirección del buzón puede escribirle cualquiera. Comprueba la forma de todo y tiene topes: 40 issues nuevos y 500 reportes al día, 20 por dirección.
- Un cierre que no pasa por .NET (falta de memoria, un fallo dentro de PDFium o de Skia) no deja reporte.
- Los errores que TeXSync ya explica, como un archivo en uso o un disco lleno, no se reportan.
