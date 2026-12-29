# Editar en equipo: dónde va y cómo seguir

Varias personas escriben a la vez en el mismo LaTeX y ven la flechita y el cursor de las demás, sin cuentas ni servidores de pago. Está en la rama `flechitas-en-vivo`, que sale de `preliminar-15`. No está en ninguna versión publicada.

Las decisiones y sus medidas están en [ADR-0050](adr/ADR-0050-editar-en-equipo.md).

## Qué hace hoy

- **Invitar** da un código para mandar por donde sea. **Entrar con un código** abre el documento de quien invitó.
- Se escribe en el código o en las páginas, y cada quien deshace solo lo suyo.
- TeXSync elige la conexión: directa y, si la red solo deja navegar, por la web hacia el equipo de quien invitó.
- Si se corta la red, cada quien sigue escribiendo y al volver se junta todo.

## Compilar y probar

Con el SDK de .NET 10:

```text
dotnet build
dotnet test --project tests/TeXSync.Tests --filter-class "*TeamTests*" --filter-class "*ArchitectureTests*"
```

**En un solo equipo,** con dos ventanas que no comparten ajustes. Cada una en su terminal de PowerShell:

```text
$env:TEXSYNC_DATOS="$env:TEMP\uno"; dotnet run --project src/TeXSync.App
$env:TEXSYNC_DATOS="$env:TEMP\dos"; dotnet run --project src/TeXSync.App
```

En la primera, abre un `.tex` y pulsa **Invitar**. En la segunda, **Entrar con un código**.

**Copia para llevar a otro Windows,** sin instalar nada:

```text
dotnet publish src/TeXSync.App -c Release -r win-x64 -p:PublishAot=false --self-contained true -p:PublishTrimmed=true -o equipo
```

Los dos equipos necesitan la misma versión de la rama: los códigos de una anterior no sirven.

## Dónde está cada cosa

| Archivo | Qué hace |
| --- | --- |
| `src/TeXSync.Collaboration/SharedText.cs`, `Change.cs` | El texto que se junta solo y el deshacer de cada quien |
| `Meeting.cs`, `Peer.cs`, `ReliableStream.cs`, `Stun.cs` | La conexión directa, el cifrado, el reenvío y volver tras un corte |
| `WebDoor.cs`, `WebLink.cs`, `Router.cs`, `Way.cs` | La entrada por la web, el permiso del módem y el cambio de camino |
| `Invitation.cs`, `Team.cs` | El código de invitación y quién está |
| `src/TeXSync.App/MainWindow.Team.cs`, `CodeEditor.Team.cs`, `TeamLayer.cs` | El cuadro En equipo, los cambios en el código y las flechitas |
| `tests/TeXSync.Tests/TeamTests.cs` | Las pruebas de todo lo anterior |

## Lo ya decidido

- El trabajo nunca se detiene por el límite de un servicio. Nadie paga y no se pide cuenta de nada; GitHub es opcional.
- TeXSync elige sola la conexión, y quien invita es el servidor de los demás.
- Sin bibliotecas nuevas: lo propio salió más ligero y más estable para LaTeX.
- No se disfraza ni imita a otra aplicación. Si una red lo bloquea a propósito, se pide permiso o se usan los datos del celular.
- Quien no coincide se pone al día directo, con un archivo de cambios o, si lo activa, por un buzón público con todo cifrado. En una red que no deja conectarse también llegan así los cambios, sin flechitas.

## Lo que falta

1. **Probar en dos equipos con Windows y dos redes reales.** Hasta ahora corrió en Linux, con redes simuladas. Hay que ver si el módem da el permiso, si entra desde datos del celular y desde una escuela, y si tras un corte de 30 segundos los textos quedan iguales.
2. **Que otra persona revise el cifrado antes de publicarlo.** Las piezas son de .NET (ECDH P-256, HKDF-SHA256, AES-256-GCM y TLS con la huella del certificado en el código), pero la forma de combinarlas es propia. Se empieza por `Peer.cs`, `Meeting.cs`, `Invitation.cs` y `WebDoor.cs`. Hoy, quien tenga el código puede entrar mientras se comparte.
3. **Ramas en el equipo:** un árbol con las versiones, crear una rama, unir y elegir cuando dos cambiaron la misma frase. Hoy esa frase queda con las dos versiones pegadas.
4. **Ponerse al día sin coincidir:** el archivo de cambios, un registro que sobreviva a un cierre de golpe y el buzón opcional.
5. **Imágenes y archivos de `\input`:** todavía no viajan.
6. **Después:** GitHub opcional, Word, y PowerPoint con PDF.

## Sin decidir

- Si dos cambian la misma frase, ¿se pregunta cuál se queda o se dejan las dos? La propuesta es preguntar.
- ¿Qué palabras usa la app? La propuesta es Rama, Unir y Propuesta.

## Al unirla con lo demás

Con `preliminar-17` choca solo el índice de `docs/adr/README.md`: se dejan las filas de las dos. Al unirla hay que volver a pasar todas las pruebas.
