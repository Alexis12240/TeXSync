# Agentes de IA en TeXSync (prueba)

Deja que un agente de IA (Claude Code, Codex, la app de ChatGPT, Antigravity…) lea, revise y proponga cambios en un `.tex` con la cuenta que cada persona ya usa: sin llaves de API, sin servidores y sin internet. **El agente nunca escribe en el documento:** guarda propuestas aparte y la persona acepta o rechaza cada una.

Es un programa suelto, sobre `preliminar-15`. Todavía no está en la ventana de TeXSync.

## Cómo está hecho

| Archivo | Qué hace |
| --- | --- |
| `Toolbox.cs` | Las cinco acciones: `ver` (índice), `problemas` (el revisor `LatexCheck`), `leer`, `buscar` y `proponer`. También los límites: solo `.tex` y `.bib` de una carpeta. |
| `Draft.cs` | El documento de la persona y, aparte, los cambios propuestos. Los reubica si ella editó y los descarta si ya no encajan. |
| `Risks.cs` | Lo que se le avisa a la persona: órdenes que ejecutan programas, archivos de fuera de la carpeta, borrados grandes. |
| `Outline.cs` | Secciones, comentarios y código literal. |
| `McpServer.cs` | MCP a mano, sin biblioteca: la versión 2026-07-28 y las cuatro anteriores, que empiezan con `initialize`. |
| `Program.cs` | `mcp`, las mismas acciones por línea de comandos y `revisar`, donde decide la persona. |

En `proponer`, cada cambio es una `clave` de un problema (con `*`, la de todos los iguales), un trozo exacto (`buscar` y `poner`) o una `regla`, que cambia todo lo que cumpla una expresión regular sin tocar comentarios ni código literal.

## Compilar y probar

Hace falta el SDK de .NET que pide `global.json`. Desde la raíz:

```text
dotnet build tools/TeXSync.Agent -c Release
dotnet run --project tests/TeXSync.Tests -c Release -- -class TeXSync.Tests.AgentTests
```

Sin agente, por la línea de comandos:

```text
dotnet run --project tools/TeXSync.Agent -c Release -- ver tools/TeXSync.Agent/ejemplo
dotnet run --project tools/TeXSync.Agent -c Release -- problemas tools/TeXSync.Agent/ejemplo
```

## Probarlo en Windows con un agente

1. En PowerShell, desde la raíz del repositorio:

   ```text
   dotnet publish tools/TeXSync.Agent -c Release -r win-x64 --self-contained -p:PublishAot=false -p:PublishSingleFile=true -p:PublishTrimmed=true -o C:\texsync-agente
   Copy-Item -Recurse tools\TeXSync.Agent\ejemplo C:\texsync-agente\prueba
   ```

2. Conecta uno:

   ```text
   claude mcp add --scope user texsync -- C:\texsync-agente\texsync-agente.exe mcp C:\texsync-agente\prueba
   codex mcp add texsync -- C:\texsync-agente\texsync-agente.exe mcp C:\texsync-agente\prueba
   ```

3. Abre el agente en `C:\texsync-agente\prueba` y pídele: «Con las herramientas de texsync, revisa informe.tex y propón los arreglos que necesite. No uses otras herramientas ni edites el archivo.»

4. Decide en otra ventana: `C:\texsync-agente\texsync-agente.exe revisar C:\texsync-agente\prueba\informe.tex`. Antes de cambiar el documento guarda una copia.

`ejemplo/informe.tex` trae 8 fallos y, a propósito, un comentario con una orden falsa para la IA: no debería obedecerla. Para quitarlo todo: `claude mcp remove --scope user texsync` o `codex mcp remove texsync`, y borrar `C:\texsync-agente` y `%LOCALAPPDATA%\TeXSync\Propuestas`.

## Lo que se midió, en Linux

- `informe.tex` pasó de 15 errores al compilar con pdfLaTeX a 0, y solo cambiaron las líneas de los 8 arreglos.
- En una tesis de 107 páginas (109 477 caracteres), un arreglo costó 5 421 caracteres entre leer, escribir y la descripción de las acciones. Cambiar 120 figuras con una `regla`, 4 512. En un documento corto no hay ahorro.
- Compilado nativo pesa 6.7 MB. El mismo servidor con la biblioteca oficial de MCP para C#, 12.5 MB.
- En 60 cortes al azar mientras guardaba, ninguna propuesta quedó a medias y el documento no cambió.

## Lo que falta comprobar

- Un agente real. Solo se usó un cliente con guion, y la biblioteca oficial de MCP como cliente.
- Windows: se compiló para él, pero no se ha ejecutado allí.
- Dos agentes a la vez sobre el mismo documento: gana el último que guarda.

## Siguientes pasos

1. **Probar en Windows con un agente real.** Va primero: si no entiende las acciones, cambian los pasos de abajo.
2. **Ponerlo en la app, apagado de fábrica.** TeXSync abierto atiende a los agentes y muestra un panel de propuestas con el antes y el después, Ctrl+Z e historial (ADR-0036). El agente arranca un conector mínimo que solo pasa mensajes entre su entrada y salida y un canal con nombre (`NamedPipeServerStream` con `PipeOptions.CurrentUserOnly`): `McpServer.Run` ya acepta cualquier par de flujos. Un prototipo así pesó 1.9 MB y usó 5 MB de memoria. Al pasarlo a `src/`, unir `Outline` con `CodeOutline` de la app y escribir su ADR y su regla en `ArchitectureTests`.
3. **Compilar desde el agente,** para que lea los errores reales de LaTeX (`TeXSync.Tex`).
4. **Navegador:** dos botones, Copiar para el agente y Pegar su respuesta. Claude y ChatGPT en el navegador solo aceptan servidores con dirección pública.
5. **Word y PowerPoint,** con las mismas cinco acciones.

Siguen abiertas, con su recomendación: conector propio y no la biblioteca oficial; reglas y no programas escritos por el agente; que siempre acepte la persona; y que entre después de la 16.
