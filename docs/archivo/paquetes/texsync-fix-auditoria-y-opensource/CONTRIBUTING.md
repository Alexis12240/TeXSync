# Guía de Contribución a TeXSync

Gracias por tu interés en contribuir a **TeXSync**. Este proyecto combina un núcleo nativo en **Rust (edition 2024)** con una aplicación de escritorio **WinUI 3 (.NET 10)** para Windows.

## Requisitos previos (Windows x64 / ARM64)

1. **Rust estable** (toolchain MSVC) con `rustfmt`, `clippy` y `cargo-deny`.
2. **Visual Studio Build Tools C++** (MSVC + Windows SDK).
3. **.NET 10 SDK** (el target del workspace de escritorio es `net10.0-windows10.0.19041.0`).
4. **FlatBuffers (`flatc` 25.2.x)** si modificas `core/crates/texsync-ffi/schema/contract.fbs`.

## Reglas arquitectónicas obligatorias

Antes de abrir un cambio, revisa [`AGENTS.md`](AGENTS.md) y [`docs/adr/README.md`](docs/adr/README.md):

- Respeta estrictamente la matriz de dependencias de los 6 crates en `core/crates/` (sin dependencias cruzadas entre `texsync-io` y `texsync-layout`).
- `TeXSync.App` solo puede comunicarse con el núcleo a través de `TeXSync.Interop` (validado automáticamente por `TeXSync.ArchTests`).
- No introduzcas código `unsafe` sin justificación y mantén la frontera `extern "C"` libre de *panics*.

## Verificación local obligatoria (sin GitHub Actions en repo privado)

Mientras el repositorio utilice verificación 100 % local, instala el hook `pre-push` antes de empezar:

```powershell
.\tools\install-hooks.ps1
```

Para ejecutar la batería completa de verificación en cualquier momento:

```powershell
dotnet run --project tools/TeXSync.Tools -- verify
```

Esto valida la matriz de dependencias, la sincronización del contrato FlatBuffers, `cargo check`, `cargo test`, `cargo clippy -- -D warnings`, `cargo fmt --check`, `cargo-deny check`, `dotnet build -c Release /warnaserror` y `dotnet test`.

## Flujo de ramas y Pull Requests

1. Crea una rama descriptiva desde `main` (`feat/...`, `fix/...`, `docs/...`).
2. Si cambias el esquema FlatBuffers, regenera el código con `dotnet run --project tools/TeXSync.Tools -- protocol`.
3. Asegúrate de que `TeXSync.Tools verify` pase en verde antes de hacer `git push`.
4. Documenta decisiones arquitectónicas relevantes en un nuevo ADR en `docs/adr/` y actualiza el índice en `docs/adr/README.md`.
