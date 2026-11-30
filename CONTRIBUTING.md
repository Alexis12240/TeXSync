# Contribuir a TeXSync

## Preparar el entorno

- Windows con el SDK de .NET 10, las herramientas de compilación C++ de Visual Studio (MSVC) y un Windows SDK.
- Rust estable con toolchain MSVC, `rustfmt`, Clippy y `cargo-deny`. La solución usa x64 de forma predeterminada. Para ARM64, prepara también el destino Rust `aarch64-pc-windows-msvc` y las herramientas MSVC de ARM64.
- El compilador `flatc` debe informar `flatc version 25.2.10` al ejecutar `flatc --version`. Esta versión corresponde a la dependencia FlatBuffers del núcleo. [Descarga oficial para Windows](https://github.com/google/flatbuffers/releases/tag/v25.2.10)

## Preparar un cambio

Trabaja en una rama y un worktree dedicados. Respeta los límites entre módulos y actualiza el ADR correspondiente si cambias el contrato FFI, el almacenamiento local o una frontera entre crates. [Reglas del repositorio](AGENTS.md) · [Registro de decisiones](docs/adr/README.md)

Si modificas `contract.fbs`, regenera el código Rust desde la raíz del repositorio con este comando. MSBuild genera la parte de C# durante la compilación.

```text
dotnet run --project tools/TeXSync.Tools -- protocol
```

## Verificar antes de compartir

Desde la raíz, instala la comprobación local previa al push y ejecuta la verificación completa.

```text
dotnet run --project tools/TeXSync.Tools -- install-hooks
dotnet run --project tools/TeXSync.Tools -- verify
```

`verify` compara el protocolo generado, comprueba la matriz de dependencias y ejecuta las pruebas, los linters y la compilación Release. Si alguna herramienta está fuera del PATH, consulta las opciones de ruta de la CLI. [Verificación local](README.md#verificación-local)

Describe en la propuesta el comportamiento que cambia, los pasos para comprobarlo y cualquier validación pendiente.

Para participar en el proyecto, consulta el [código de conducta](CODE_OF_CONDUCT.md). Si detectas una vulnerabilidad, sigue la [política de seguridad](SECURITY.md).
