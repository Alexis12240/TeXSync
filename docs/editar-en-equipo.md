# Editar en equipo: dónde va y cómo seguir

Varias personas escriben a la vez en el mismo LaTeX y ven la flechita y el cursor de las demás, sin cuentas ni servidores de pago. Nació en la rama `flechitas-en-vivo` y ya está unida con `preliminar-18`. No está en ninguna versión publicada.

Las decisiones y sus medidas están en [ADR-0050](adr/ADR-0050-editar-en-equipo.md).

## Qué hace hoy

- **Invitar** da un código para mandar por donde sea. **Entrar con un código** abre el documento de quien invitó.
- Se escribe en el código o en las páginas, y cada quien deshace solo lo suyo.
- TeXSync elige la conexión: directa y, si la red solo deja navegar, por la web hacia el equipo de quien invitó.
- Quien invita puede sacar a alguien y cerrar o abrir la entrada. A quien no puede entrar se le dice por qué.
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

## Lo que falta, en orden

1. **Probar en dos equipos con Windows y dos redes reales.** Hasta ahora corrió en Linux, con redes simuladas. Hay que ver si el módem da el permiso, si entra desde datos del celular y desde una escuela, y si tras un corte de 30 segundos los textos quedan iguales. Lo que salga aquí puede cambiar todo lo demás.
2. **Que otra persona revise el cifrado antes de publicarlo.** Las piezas son de .NET (ECDH P-256, HKDF-SHA256, AES-256-GCM y TLS con la huella del certificado en el código), pero la forma de combinarlas es propia. Ya hubo un fallo: la clave de quien invita, que es el código, iba a la vista en los primeros paquetes. Se empieza por `Peer.cs`, `Meeting.cs`, `Invitation.cs` y `WebDoor.cs`.
3. **Imágenes y archivos de `\input`.** Hoy quien entra ve el hueco de cada figura. Hay que mandar los archivos que nombra el documento, solo de su carpeta, con un límite de tamaño y guardados junto a la copia de quien entra.
4. **Seguir después de cerrar TeXSync.** Si quien invitó cierra o se le va la luz, hace falta otra invitación. Con la clave y el registro de cambios guardados, el mismo código serviría al volver a abrir el documento.
5. **Ponerse al día sin coincidir:** el archivo de cambios y el buzón opcional. Usa el mismo registro del punto 4.
6. **Ramas en el equipo:** un árbol con las versiones, crear una rama, unir y elegir cuando dos cambiaron la misma frase. Hoy esa frase queda con las dos versiones pegadas.
7. **Después:** solo leer o solo comentar, GitHub opcional, Word, y PowerPoint con PDF.

## Sin decidir

- Si dos cambian la misma frase, ¿se pregunta cuál se queda o se dejan las dos? La propuesta es preguntar.
- ¿Qué palabras usa la app? La propuesta es Rama, Unir y Propuesta.
