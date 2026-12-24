# Publicar una versión

Todo se hace desde un equipo de Windows, con el SDK de .NET 10, PowerShell 7 y las herramientas de C++ de Visual Studio. GitHub solo guarda los archivos: no compila ni prueba nada.

La versión está en `Directory.Build.props`. Con guion (`0.1.0-preliminar.2`) sale por el canal preliminar; sin él (`0.1.0`), es estable.

## Una sola vez

1. Crear la clave. Queda en el almacén de Windows y no se puede copiar:

   ```text
   dotnet run --project tools/TeXSync.Release -- clave
   ```

2. Poner la línea que enseña en `ChannelFile.PublicKeys` (`src/TeXSync.Distribution/Release.cs`) y subirla. Hasta entonces la app no busca actualizaciones.
3. Crear en GitHub la rama `actualizaciones`, vacía.

## Cada versión

1. Cambiar `<Version>` y escribir en `notas.txt` qué cambia, una línea por cosa: es lo que se lee en la app.
2. Hacer el instalador, que queda en `artifacts/TeXSync-0.1.0-preliminar.2.exe`:

   ```text
   pwsh tools/empaquetar.ps1
   ```

3. Probarlo. El guion instala, abre, actualiza y quita TeXSync de verdad: al final hay que volver a instalarlo.

   ```text
   pwsh tools/probar-instalador.ps1 artifacts/TeXSync-0.1.0-preliminar.2.exe
   ```

4. Crear en la página de versiones de GitHub la versión `v0.1.0-preliminar.2`, adjuntar ese mismo `.exe` y publicarla. Si es preliminar, marcarla como tal.
5. Firmar lo que ofrece el canal y subir el archivo a la rama `actualizaciones`:

   ```text
   dotnet run --project tools/TeXSync.Release -- ofrecer preliminar TeXSync-0.1.0-preliminar.2.exe notas.txt preliminar.json
   ```

   La app lo ve en unas horas, o al momento con «Buscar ahora». Una versión estable se ofrece también en el canal preliminar, para que nadie se quede atrás.

Para retirar una versión, se vuelve a subir el archivo anterior del canal. Quien ya la tenga no baja de versión.

## Probar el LaTeX pequeño

Descarga el LaTeX de TeXSync, compila y agrega los paquetes que falten, con la red real:

```text
$env:TEXSYNC_PROBAR_LATEX = 1
dotnet run --project tests/TeXSync.Tests -c Release -- -class TeXSync.Tests.TexTests
```
