# Publicar una versión

La versión está en `Directory.Build.props`. Con guion (`0.1.0-preliminar.2`) sale por el canal preliminar; sin él (`0.1.0`), es estable.

## Una sola vez

1. En el equipo de Windows desde el que se publica, crear la clave. Queda en el almacén de Windows y no se puede copiar:

   ```text
   dotnet run --project tools/TeXSync.Release -- clave
   ```

2. Poner la línea que enseña en `ChannelFile.PublicKeys` (`src/TeXSync.Distribution/Release.cs`) y subirla. Hasta entonces la app no busca actualizaciones.
3. Crear en GitHub la rama `actualizaciones`, vacía.

## Cada versión

1. Cambiar `<Version>` y escribir en `notas.txt` qué cambia, una línea por cosa: es lo que se lee en la app.
2. Etiquetar y subir la etiqueta: `git tag v0.1.0-preliminar.2` y `git push origin v0.1.0-preliminar.2`. GitHub hace el instalador, lo prueba y lo deja en un borrador que solo ven quienes administran el repositorio.
3. Descargar ese `.exe` del borrador, probarlo y publicar el borrador.
4. Firmar lo que ofrece el canal y subir el archivo a la rama `actualizaciones`:

   ```text
   dotnet run --project tools/TeXSync.Release -- ofrecer preliminar TeXSync-0.1.0-preliminar.2.exe notas.txt preliminar.json
   ```

   La app lo ve en unas horas, o al momento con «Buscar ahora». Una versión estable se ofrece también en el canal preliminar, para que nadie se quede atrás.

Para retirar una versión, se vuelve a subir el archivo anterior del canal. Quien ya la tenga no baja de versión.

## Hacer el instalador en casa

`pwsh tools/empaquetar.ps1`, con el SDK de .NET 10 y las herramientas de C++ de Visual Studio. Lo deja en `artifacts/`.
