# Guía de Contribución a TeXSync

Gracias por tu interés en contribuir a **TeXSync** (núcleo **Rust edition 2024** + escritorio **WinUI 3 / .NET 10**).

## Requisitos previos (Windows x64 / ARM64)

1. **Rust estable** (MSVC) con `rustfmt`, `clippy` y `cargo-deny`.
2. **Visual Studio Build Tools C++** (MSVC + Windows SDK).
3. **.NET 10 SDK** (`net10.0-windows10.0.19041.0`).
4. **FlatBuffers (`flatc` 25.2.x)** si modificas `core/crates/texsync-ffi/schema/contract.fbs`.

## Verificación local obligatoria (vía `dotnet`, sin GitHub Actions ni `.ps1`)

Instala el hook local `pre-push` usando la propia CLI `TeXSync.Tools`:

```bash
dotnet run --project tools/TeXSync.Tools -- install-hooks
```

Ejecuta la verificación completa antes de cada push:

```bash
dotnet run --project tools/TeXSync.Tools -- verify
```

Valida matriz de dependencias, contrato FlatBuffers, `cargo check/test/clippy/fmt`, `cargo-deny check`, `dotnet build -c Release /warnaserror` y `dotnet test`.
