# TeXSync — Paquete Completo de Íconos (Versión 1C Oficial)

## 1. Ícono Principal de la Aplicación
- **`TeXSync.ico`**: Ícono multi-resolución (`16px` a `256px`) para el ejecutable de Windows (`desktop/TeXSync.App/TeXSync.App.csproj`).
- **`Assets/`**: Recursos PNG transparentes para `Package.appxmanifest` de **WinUI 3** (`desktop/TeXSync.App/Assets/`) y `AppIcon-1024.png` para el `README.md`.

## 2. Bandeja del Sistema (System Tray — Monocromos)
- **`Tray/TeXSync-Tray-Light.ico`** y **`Tray-Light-*.png`**: Monograma `TS` en blanco puro para barra de tareas en modo oscuro.
- **`Tray/TeXSync-Tray-Dark.ico`** y **`Tray-Dark-*.png`**: Monograma `TS` en grafito oscuro (`#18181B`) para barra de tareas en modo claro.

## 3. Tipo de Archivo `.tsync` (Explorador de Windows)
- El icono de documento se mantiene en el proyecto WinUI. El build y la publicación lo copian a `Assets/TeXSyncDocument.ico`, la ruta que usa la asociación de Windows. [TeXSyncDocument.ico](../desktop/TeXSync.App/Assets/Formats/ico/TeXSyncDocument.ico)
- Las imágenes `FileType/TsyncDocument-*.png` conservan la hoja editorial blanca con franja lateral y monograma `TS` en azul oficial `#1E40AF`.

Al iniciar la versión sin empaquetar, TeXSync registra el tipo para el usuario actual y respeta cualquier aplicación predeterminada existente.
