# DESIGN.md — Sistema de Diseño de TeXSync (Windows Nativo)

Este documento define la identidad visual, los tokens de diseño, la ergonomía y las reglas de interfaz de **TeXSync**. Sirve de referencia para las pantallas en **Google Stitch** (`stitch.google.com`) y para su implementación en **WinUI 3 (C# .NET 10) con Win2D/Direct2D**.

---

## Cinta y barra de título del prototipo Win32

Material Design 3 para escritorio guía los estados, las superficies y la forma de los controles propios. Material Symbols Outlined es el catálogo preferido para comandos e indicadores. Se conservan la marca de TeXSync, la tipografía de Windows, los controles de ventana del sistema y los caracteres literales del selector de símbolos.

- Usa iconos de 16 px lógicos en filas compactas y 24 px en mosaicos y en el indicador del título. Los iconos adoptan el color del texto y los estados se distinguen al pasar el puntero, al pulsar y al enfocar con el teclado.
- Los desplegables mantienen el teclado de Windows y se anclan al botón. El título conserva el indicador junto al texto. Los menús dibujados por TeXSync usan el mismo catálogo para las flechas y las selecciones.
- Autoguardado adapta la forma del interruptor Material a una pista de 44 × 26 px lógicos. Al activarlo cambian la posición y el tamaño del pulgar y aparece una marca. En ancho reducido se oculta la etiqueta visual y se conserva el nombre accesible con el estado.
- En alto contraste se usan los colores del sistema. Los controles nativos que dibuja Windows conservan su apariencia y comportamiento.

[Material Design 3 para escritorio](https://m3.material.io/foundations/desktop/components) · [Interruptor Material](https://m3.material.io/components/switch/overview) · [Estado del prototipo](ESTADO_PROTOTIPO_WIN32.md)

## 1. Filosofía Visual: "Calma Editorial"

TeXSync está diseñado para personas que escriben documentos reales (tesis, artículos, reportes técnicos, presentaciones) y **no quieren sentirse dentro de un IDE ni de una herramienta de programación**.

- **El documento es el protagonista:** La interfaz rodea al documento con superficies neutras y tranquilas; nunca compite visualmente con el texto ni con las figuras.
- **Cero jerga técnica en pantalla:** Prohibido mostrar al usuario final términos como *Rust*, *CRDT*, *AST*, *FFI*, *RAM*, *caché de paquetes* o *WebRTC*. En su lugar, usar lenguaje cotidiano: *"Guardado local"*, *"Sin conexión (cambios guardados)"*, *"Listo para Word"*.
- **Cero estética "hecha por IA":** Sin gradientes llamativos, sin tarjetas con sombras excesivas, sin barras laterales saturadas de iconos, sin tres botones primarios compitiendo en la misma barra.
- **Una acción primaria por pantalla:** En la barra superior, el único botón con color de acento sólido es **Exportar**. Todo lo demás es secundario o discreto.

---

## 2. Tokens de Color (Modo Claro por Defecto)

Todos los pares texto/fondo cumplen contraste WCAG $\ge 4.5:1$.

| Token | Hex | Uso |
| :--- | :--- | :--- |
| `--bg-chrome` | `#F6F7F9` | Barra superior, paneles laterales y lienzo detrás de la hoja |
| `--bg-surface` | `#FFFFFF` | Área de escritura, hoja de vista previa y menús emergentes |
| `--bg-subtle` | `#EEF0F4` | Estados hover, pestañas activas discretas y bloques de código/ecuación |
| `--border-hairline` | `#E2E5EC` | Divisores finos de 1px entre paneles y bordes de botones secundarios |
| `--text-primary` | `#18181B` | Títulos, texto del documento y etiquetas principales |
| `--text-secondary` | `#52525B` | Iconos, pestañas inactivas, texto de ayuda y conteo de palabras |
| `--text-muted` | `#8B92A0` | Placeholders y metadatos secundarios |
| `--accent-primary` | `#1E40AF` | Botón **Exportar**, selección activa de bloque y foco de teclado |
| `--accent-hover` | `#1D4ED8` | Estado hover del botón primario |
| `--status-synced` | `#0F766E` | Punto discreto de guardado/sincronización |
| `--status-offline` | `#B45309` | Aviso sereno de modo sin conexión (sin tonos rojos alarmantes) |
| `--peer-1` / `--peer-2` | `#C2410C` / `#0F766E` | Cursores y etiquetas de colaboradores en vivo |

---

## 3. Tipografía, Espaciado y Geometría

- **Tipografía de interfaz (UI):** `Segoe UI Variable` en Windows 11 (`Inter` en prototipos web/Stitch).
  - Título del documento: `14px`, Semibold (`600`).
  - Controles, menús y pestañas: `13px`, Regular/Medium (`400`/`500`).
  - Metadatos y pie de estado: `12px`, Regular (`400`).
- **Tipografía del documento (Vista previa):** `Charter`, `Source Serif 4` o `Georgia` para tesis/artículos; `Segoe UI` / `Inter` para presentaciones.
- **Ritmo espacial:** Escala base de `4px` (`8px`, `12px`, `16px`, `24px`).
- **Radios de borde (Windows 11):** `6px` en botones y controles pequeños, `8px` en menús y tarjetas de comentarios, `4px` en la hoja de vista previa (sombra muy sutil `0 1px 4px rgba(15, 23, 42, 0.08)`).

---

## 4. Estructura de Pantalla Principal (Estilo Canvas)

1. **Barra superior (`52px` de alto, una sola línea):**
   - Izquierda: Botón de colapsar panel lateral + título editable del documento + indicador discreto de estado (*"Guardado local"* o *"Sin conexión"*).
   - Centro: Selector segmentado de 3 estados (**Escribir** | **Dividida** | **Vista previa**).
   - Derecha: Avatares circulares compactos de colaboradores (máx. 3 visibles) + botón **Comentarios** + botón primario **Exportar** (despliega Word `.docx`, PowerPoint `.pptx`, PDF, EPUB/HTML).
2. **Panel izquierdo colapsable (`240px`):**
   - Navegación limpia con 3 pestañas simples: **Esquema** (encabezados del documento), **Citas** (gestor de referencias con inserción en 1 clic) y **Plantillas** (Tesis Word/APA, Artículo IEEE, Presentación PowerPoint).
3. **Área central dividida y redimensionable (selectores independientes por panel):**
   - **Selector por panel (`Izquierda` y `Derecha`) + botón `Intercambiar`:** El usuario elige libremente entre qué dos vistas trabajar lado a lado: `Código LaTeX (.tex)`, `Editor Visual (Sin código)`, `Vista Word (.docx)`, `Vista PDF (.pdf)` o `Vista PowerPoint (.pptx)` (por ejemplo, `Código LaTeX ↔ Word (.docx)` o `Editor Visual ↔ PowerPoint (.pptx)`).
   - **Edición directa sobre la vista previa:** Permite agregar, reordenar o eliminar bloques (secciones, figuras, ecuaciones) y editar directamente sobre la hoja renderizada de Word/PDF/PowerPoint sincronizando el código LaTeX en vivo. En la Fase 2, el flujo de PDF comprende la vista previa editable de proyectos TeXSync y la exportación.
   - **Punteros en vivo de colaboradores:** Cursores con flecha de color y etiqueta de nombre moviéndose en tiempo real sobre el documento (activables/ocultables desde los avatares en la barra superior).
4. **Panel derecho colapsable (`280px`):**
   - Hilos de **Comentarios** anclados al bloque seleccionado, con botón *Resolver* y campo simple para responder.
5. **Barra inferior ultra-discreta (`28px`):**
   - Izquierda: `Página X de Y · N palabras`.
   - Derecha: Formato activo (`Listo para Word .docx`) y control de zoom (`- 100% +`).

---

## 5. Prompt Listo para Google Stitch

Copia y pega este prompt en [Google Stitch](https://stitch.google.com/) (seleccionando plataforma **Web / Desktop**) junto con las reglas de este `DESIGN.md` para generar y comparar variantes visuales:

```text
Platform: Desktop web / native Windows 11 application (1440x900).

Product context: TeXSync is a calm, distraction-free document editor for university students and engineers writing theses and reports who need clean Word (.docx), PowerPoint (.pptx), and PDF exports without ever seeing code or LaTeX syntax.

Primary goal: Write and visually refine a thesis in a split-view canvas, click directly on a figure in the live page preview to adjust it, review a collaborator's comment, and export cleanly to Word or PDF.

Layout and components:
1. Minimal 52px top bar on #F6F7F9 background with 1px #E2E5EC bottom border: left has a sidebar toggle icon, editable document title "Tesis — Control Inteligente", and a subtle teal dot saying "Guardado local"; center has a 3-way segmented control ("Escribir" | "Dividida" [active] | "Vista previa"); right has 2 compact circular collaborator avatars, a subtle "Comentarios" button, and ONE solid blue primary button "Exportar" (#1E40AF).
2. Collapsible 240px left sidebar (#F6F7F9) with 3 simple tabs ("Esquema", "Citas", "Plantillas") showing a clean numbered thesis outline ("1. Introducción", "2. Marco Teórico" [active], "3. Metodología", "4. Resultados").
3. Split-screen main workspace: left half is a clean white writing canvas (#FFFFFF) with a quiet single-row formatting toolbar (Bold, Italic, + Figura, + Ecuación, + Cita), natural thesis prose, a subtle collaborator cursor labeled "María", an embedded chart figure, and a clean math equation; right half sits on #F6F7F9 holding a crisp white A4 document page preview with serif academic typography where the figure has a subtle blue selection ring and a tiny floating toolbar ("85%", "Editar", "Comentar").
4. Collapsible 280px right panel (#FFFFFF) showing "Comentarios" with two calm anchored comment cards (from "María" and "Asesor") with a "Resolver" link and a simple reply input at the bottom.
5. Quiet 28px bottom status bar showing only "Página 1 de 12 · 1,240 palabras" on the left and "Compatible con Word (.docx) · 100%" on the right.

Visual style and constraints:
- Calm editorial minimalism inspired by Google Docs Canvas and native Windows 11 apps.
- Light mode, neutral surfaces (#F6F7F9, #FFFFFF), hairline borders (#E2E5EC), Inter/Segoe UI for chrome, serif font inside the A4 page preview.
- NO neon gradients, NO heavy drop shadows, NO dark developer panels, NO technical jargon (no RAM/CPU/code/CRDT/debug indicators), NO crowded icon grids.
- All labels and sample thesis text in natural Spanish.
```
