# ADR-0040: Un solo instalador y canales firmados en GitHub

- **Estado:** Vigente.
- **Fecha:** 2026-12-24

## Contexto

TeXSync tiene que servir desde el primer minuto: descargar un `.exe`, abrirlo y ya. Después, las versiones nuevas deben llegar solas, de un sitio gratuito y sin que nadie pueda colar otra cosa en su lugar.

## Decisión

1. **El instalador es un programa propio** (`TeXSync.Setup`), un solo `.exe` con la app en un ZIP dentro. Usa la misma animación de la app, desde los mismos archivos. No es Native AOT porque las librerías de Skia irían sueltas a su lado.
2. **Se instala para cada usuario**, en `%LOCALAPPDATA%\Programs\TeXSync`, sin permisos de administrador.
3. **Una versión nueva se prepara al lado y se cambia la carpeta entera.** Si algo falla, queda la anterior. Nunca se borra una carpeta que no hizo el instalador.
4. **Hay dos canales: estable y preliminar.** Cada uno es un archivo JSON en la rama `actualizaciones`, con la versión, qué cambia, y el tamaño y la huella SHA-256 del instalador, que está en las versiones de GitHub.
5. **El archivo del canal va firmado** (ECDSA P-256) y la app trae la clave pública. Quien consiga entrar al repositorio no puede publicar una actualización sin la clave, que vive en el almacén de Windows de quien publica y no se puede copiar.
6. **Actualizar es volver a pasar el instalador** con `--actualizar`: una sola ruta para instalar y actualizar.
7. **Nunca se reinicia sin preguntar.** Se elige entre avisar, descargar sola o nada.

8. **La app que se instala es Native AOT** desde la 0.1.0-preliminar.13: abre antes y ocupa menos. A cambio, el instalador solo se puede hacer en Windows, y las pruebas se pasan también compiladas en nativo.

## Consecuencias

- El `.exe` no lleva la firma de un certificado de Windows, que se paga: SmartScreen avisa la primera vez.
- La clave principal no tiene copia. Si se pierde, firma la de reserva, que la app también acepta: un archivo cifrado con una contraseña, guardado fuera del equipo y del repositorio. Si se pierden las dos, hay que volver a instalar a mano.
- Cada actualización descarga la app entera, no solo lo que cambió.
- Los pasos para publicar están en [publicar.md](../publicar.md).
