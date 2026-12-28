# Publicar una versión

El instalador se hace entero en un equipo de Windows, con el SDK de .NET que pide `global.json`, PowerShell 7 y «Desarrollo para el escritorio con C++» de Visual Studio: la app es Native AOT, y la de Windows solo se compila en Windows. El código, las pruebas, las notas y el cambio de versión se pueden preparar en cualquier otro. GitHub solo guarda los archivos: no compila ni prueba nada.

La versión está en `Directory.Build.props`. Con guion (`0.1.0-preliminar.2`) sale por el canal preliminar; sin él (`0.1.0`), es estable.

## Una sola vez

1. Crear la clave. Queda en el almacén de Windows y no se puede copiar:

   ```text
   dotnet run --project tools/TeXSync.Release -- clave
   ```

2. Poner la línea que enseña en `ChannelFile.PublicKeys` (`src/TeXSync.Distribution/Release.cs`) y subirla. Hasta entonces la app no busca actualizaciones.
3. Crear en GitHub la rama `actualizaciones`, vacía.
4. Crear la clave de reserva, por si se pierde el equipo con la principal. La contraseña la teclea quien publica en una ventana de PowerShell: no se ve, y el programa no la acepta de un guion ni de otro programa.

   ```text
   dotnet run --project tools/TeXSync.Release -- reserva crear "$HOME\TeXSync-reserva.pem"
   ```

   Añadir la línea que enseña a `ChannelFile.PublicKeys`, junto a la otra. Copiar el archivo fuera del equipo, comprobar la copia con `reserva comprobar` y borrar el original. La contraseña se guarda aparte del archivo.

## Cada versión

Antes, en cualquier equipo: cambiar `<Version>`, escribir en `notas.txt` qué cambia, una línea por cosa (es lo que se lee en la app), pasar las pruebas también en nativo (`pwsh tools/probar-nativo.ps1`) y subir el commit.

En el equipo de Windows, desde la carpeta del repositorio:

1. Ponerse en el commit. TeXSync, cerrado y sin nada pendiente de guardar.

   ```text
   git fetch origin
   git switch --detach <commit>
   ```

2. Hacer el instalador. Para si el commit no es ese, si hay cambios sin guardar o si la app no salió en nativo. Al acabar dice dónde está, su tamaño y su SHA-256.

   ```text
   pwsh tools/empaquetar.ps1 -Commit <commit>
   ```

   Si se queja del enlazador, faltan las herramientas de C++. Los avisos `IL2xxx` e `IL3xxx` son errores: algo de la app no existiría al abrirla. No se callan, se arreglan.

3. Probarlo. Instala la versión publicada, actualiza desde ella, comprueba que no queda ningún archivo de la anterior, abre la app y lo quita todo. Después deja puesta la versión publicada, como estaba: por eso no empieza sin `-Anterior`, que se descarga de la página de versiones. El LaTeX pequeño de TeXSync y los ajustes se apartan mientras tanto y vuelven a su sitio aunque la prueba falle o se cierre la ventana a la mitad. Si se apagó el equipo, los devuelve `pwsh tools/probar-instalador.ps1 -Devolver`, o la prueba siguiente.

   ```text
   pwsh tools/probar-instalador.ps1 artifacts/TeXSync-0.1.0-preliminar.13.exe -Anterior $HOME/Downloads/TeXSync-0.1.0-preliminar.12.exe
   ```

4. Instalar la nueva con doble clic y pasar la lista de abajo.
5. Con el sí de quien publica, crear en la página de versiones de GitHub la versión `v0.1.0-preliminar.13` en ese commit, adjuntar ese mismo `.exe` y publicarla. Si es preliminar, marcarla como tal.
6. Firmar lo que ofrece el canal y subir el archivo a la rama `actualizaciones`:

   ```text
   dotnet run --project tools/TeXSync.Release -- ofrecer preliminar artifacts/TeXSync-0.1.0-preliminar.13.exe notas.txt preliminar.json
   ```

   La app lo ve en unas horas, o al momento con «Buscar ahora». Una versión estable se ofrece también en el canal preliminar, para que nadie se quede atrás.

7. Actualizar desde la app de verdad, y borrar `artifacts`: ocupa varios GB.

Para retirar una versión, se vuelve a subir el archivo anterior del canal. Quien ya la tenga no baja de versión.

Para abrir una copia de prueba sin tocar los recientes ni los ajustes de quien usa el equipo, se le da otra carpeta:

```text
$env:TEXSYNC_DATOS = "$env:TEMP/texsync-prueba"
artifacts/instalador/app/TeXSync.exe
```

Ahí van los ajustes, los recientes, el diccionario, el historial, las copias de recuperación y los dibujos. El LaTeX sigue siendo el del equipo: los paquetes que se agreguen o se quiten desde la copia cambian de verdad.

El instalador no se rehace después de probarlo: se publica el mismo archivo, porque cada compilación da otra huella.

### Lo que hay que ver en la versión nativa

`probar-nativo.ps1` ya pasa en nativo las pruebas de leer y guardar Word, PowerPoint, LaTeX, RTF, HTML y PDF, dibujar páginas, gráficos y fórmulas, proyectos `.tsync`, corrector, comentarios, firma del canal y mensajes de error. En Linux fallan 10 que también fallan sin nativo (letra Symbol y archivos abiertos por otro programa). Queda lo que solo se ve en Windows y con la app puesta:

| Qué | Cómo se sabe que va bien |
| --- | --- |
| Abrir con doble clic un `.tsync`, y con «Abrir con» un Word, un PowerPoint con formas, un LaTeX y un PDF | Se abren y se ven; acentos y emoji incluidos |
| Exportar un Word con imágenes, un gráfico, SmartArt y fórmulas a PDF | El PDF se abre en otro programa, con todo en su sitio |
| Una imagen EMF o WMF dentro de un Word | Se dibuja: usa GDI+ de Windows |
| Guardar un Word y un PowerPoint editados | Office los abre sin ofrecer repararlos |
| Copiar y pegar entre TeXSync y Word, en los dos sentidos | Llegan el formato y las imágenes. Las fórmulas se pueden editar, y un comentario de Word llega como comentario, con su hora |
| Un LaTeX que pida un paquete que falta | Se agrega solo y sale el PDF; XeLaTeX encuentra las letras de Windows |
| Configuración, LaTeX: ver los paquetes, agregar uno y quitarlo | Termina sin aviso. En un LaTeX que no es de TeXSync, solo si su dueño lo permitió |
| Un `.tsync` con comentarios, historial y dos archivos | Al cerrarlo y abrirlo sigue todo; una versión anterior se puede ver |
| Escribir una falta en español | Se subraya y el clic derecho propone la palabra |
| Imprimir en «Microsoft Print to PDF» y en una impresora de verdad: dos copias, un intervalo de páginas y una hoja horizontal | Sale cada página en su papel y su orientación, sin abrir otro programa. Al cancelar el nombre del archivo, no avisa de un error |
| Un error a propósito: abrir un `.docx` que no lo es, y buscar versiones sin red | Lo dice en español, con la causa y sin rutas |
| Buscar versiones | «Está al día», o la nueva; no «canal dañado» |
| Cambiar de tema con el menú abierto y ver las animaciones | Cambia entero y sin saltos |
| Cerrar y volver a abrir | Conserva ajustes, recientes y LaTeX elegido |

Si algo falla solo en nativo, casi siempre es algo que se busca por su nombre mientras la app está abierta. Se le hace una prueba, que lo encontrará `probar-nativo.ps1`, y se arregla sin buscar por nombre.

### Qué cambia al compilar en nativo

- **Instalar y actualizar:** nada. La carpeta se cambia entera por la nueva, así que da igual que la versión anterior tuviera muchos más archivos. Los ajustes, los documentos y el LaTeX están en otro sitio.
- **Descargas y firma:** nada. La huella y la firma son del instalador, no de la app, y una descarga a medias lleva en su nombre la huella: nunca se completa con otra versión.
- **Quitar:** nada. Borra la carpeta entera.
- **El instalador** sigue llevando .NET dentro, en un solo `.exe`.
- **Volver atrás:** `dotnet publish src/TeXSync.App -r win-x64 -p:PublishAot=false --self-contained true -p:PublishTrimmed=true` hace la app con .NET dentro, también en Linux. Nunca se publican las dos con el mismo número de versión.

Para medir lo que tarda en salir la ventana, con TeXSync cerrado y sin contar la primera vez:

```powershell
1..6 | % {
    $t = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process "$env:LOCALAPPDATA\Programs\TeXSync\TeXSync.exe" -PassThru
    while (!$p.HasExited -and $p.MainWindowHandle -eq 0) { Start-Sleep -Milliseconds 5; $p.Refresh() }
    '{0} ms' -f $t.ElapsedMilliseconds
    $null = $p.CloseMainWindow(); $p.WaitForExit()
}
```

## Si se pierde la clave principal

Solo sirve para quien ya tenga una versión que acepte la de reserva.

1. En el equipo nuevo, crear otra clave principal con `clave`.
2. En `ChannelFile.PublicKeys`, quitar la perdida y poner la nueva, sin tocar la de reserva. Hacer la versión como siempre.
3. Firmar el canal con la reserva, en una ventana de PowerShell:

   ```text
   dotnet run --project tools/TeXSync.Release -- ofrecer preliminar TeXSync-0.1.0-preliminar.9.exe notas.txt preliminar.json D:\TeXSync-reserva.pem
   ```

4. Seguir firmando con la reserva hasta que todos hayan actualizado: quien aún tenga una versión anterior no conoce la clave nueva.

## Probar el LaTeX pequeño

Descarga el LaTeX de TeXSync, compila y agrega los paquetes que falten, con la red real:

```text
$env:TEXSYNC_PROBAR_LATEX = 1
dotnet run --project tests/TeXSync.Tests -c Release -- -class TeXSync.Tests.TexTests
```
