# El buzón de reportes

Recibe los reportes anónimos de TeXSync y los pone como issues en un repositorio de GitHub. Por qué existe y qué datos admite: [ADR-0048](../../docs/adr/ADR-0048-reportes-de-fallos.md).

## Ponerlo en marcha

1. En GitHub, crea un repositorio **privado**, `TeXSync-fallos`. Si se llama de otra forma, cámbialo en `wrangler.jsonc`.
2. En GitHub, Settings, Developer settings, Fine-grained tokens, crea una llave que solo alcance ese repositorio, con el permiso **Issues: Read and write** y ningún otro.
3. Crea una cuenta de Cloudflare. Basta el plan gratuito.
4. Desde esta carpeta, con Node instalado:

   ```text
   npx wrangler login
   npx wrangler deploy
   npx wrangler secret put LLAVE_GITHUB
   ```

   El último pide la llave y la guarda cifrada en Cloudflare. No la escribas en ningún archivo.
5. Pon la dirección que da `deploy` (`https://texsync-buzon.….workers.dev`) en `FaultReports.Mailbox`, en `src/TeXSync.App/FaultReports.cs`.

Un mes antes de que la llave venza, el buzón abre un issue que lo dice y explica cómo cambiarla. Si vence, el buzón deja de aceptar y TeXSync guarda los reportes hasta que se ponga otra.

## Probarlo sin mandar nada

```text
node github-de-mentira.mjs 8791
npx wrangler dev --port 8790 --var LLAVE_GITHUB:de-mentira --var GITHUB_API:http://127.0.0.1:8791
```

Lo que llega a `http://127.0.0.1:8790` se ve en `http://127.0.0.1:8791`.
