<!-- SPDX-License-Identifier: Apache-2.0 -->
# Estado del prototipo Win32

El [prototipo](../../desktop/TeXSync.NativePreview) evalúa una superficie de edición y una cinta personalizada. La aplicación principal sigue siendo WinUI 3. La [decisión de arquitectura](../adr/ADR-0023-prototipo-superficie-win32.md) describe el alcance y el puente hacia Rust.

## Implementado

| Área | Alcance comprobable |
| --- | --- |
| Edición de texto | Clic sobre el renglón, ajuste al ancho, párrafos, tabulación, selección, portapapeles de texto, deshacer y rehacer. Búsqueda y reemplazo flotantes. |
| Barra superior | Guardar y Guardar como, autoguardado después del primer guardado, historial de texto, cambio de título, preferencias básicas de la superficie y exportación PDF. Minimizar, maximizar y cerrar son controles de Windows. |
| Cinta | Siete pestañas, grupos compactos y desbordamiento. Catálogo de 173 iconos con 141 de Material Symbols Outlined. Menús conectados para símbolos, fecha, saltos y zoom. |
| Documento | Escala de hoja y texto conjuntamente. Edición de texto enviada a Rust. Guardado local del documento de prueba y exportación PDF. |

## Pendientes en Win32

| Prioridad | Entrega pendiente | Cómo comprobarla |
| --- | --- | --- |
| 1 | Insertar imágenes locales y desde recursos del proyecto. Pegar imágenes y arrastrarlas a la hoja. | Una imagen se guarda con su nombre original saneado, reaparece al abrir el proyecto y se exporta en la posición visible. |
| 2 | Selección y edición de objetos. Tamaño proporcional, recorte sobre la hoja, capas, estilos, ajuste de texto, selección múltiple y agrupación. | Borrar, deshacer y rehacer restauran el objeto y sus propiedades. La vista y el PDF coinciden después de cada cambio. |
| 3 | Galería de formas y cuadrícula de tablas. Edición de celdas, dimensiones y estilos. | Se puede dibujar una forma desde la galería y crear o redimensionar una tabla desde la hoja, en ambos anchos de cinta. |
| 4 | Conectar formato, encabezados, pies, ecuaciones, citas y comandos pendientes de los desplegables. | Cada opción habilitada cambia el documento o la vista según su etiqueta. El inventario del catálogo permite localizar entradas sin comando. |
| 5 | Abrir proyectos existentes, conectar Dividida, Vista final y Comentarios, y paginación editable. | La vista dividida sincroniza el documento con LaTeX o PDF, muestra el mismo contenido y conserva la selección al actualizar. |
| 6 | Validación visual completa de menús y controles personalizados. | Revisar estado activo, foco, contraste y desbordamiento en claro, oscuro y alto contraste, al 100 %, 125 % y 150 %. |

La app WinUI ya dispone de rutas para insertar y pegar imágenes, insertar formas y editar tablas. El prototipo Win32 aún necesita mostrar, seleccionar y editar objetos a través de `TeXSync.Interop`. La publicación del prototipo en una rama de desarrollo documenta el experimento y sus avances.

## Verificación local

```text
dotnet run --project tools/TeXSync.Tools -- verify
dotnet run --project tools/TeXSync.Tools -- win32-preview --smoke
```

El primer comando verifica la aplicación WinUI y el núcleo. El segundo compila y prueba el prototipo Win32, incluida la rasterización del catálogo, el ajuste de la cinta, la edición de texto, el guardado y la exportación. Las pruebas manuales de apariencia son complementarias.
