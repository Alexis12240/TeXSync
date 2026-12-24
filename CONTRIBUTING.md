# Contribuir a TeXSync

## Preparar el entorno

Solo necesitas el [SDK de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0), en Windows, macOS o Linux. No hace falta Rust, Visual Studio ni compiladores de C++.

## Preparar un cambio

Trabaja en una rama propia. Respeta los límites entre módulos y registra un ADR si cambias una frontera, un formato de almacenamiento o el stack. [Reglas del repositorio](AGENTS.md) · [Registro de decisiones](docs/adr/README.md)

## Verificar antes de compartir

```text
dotnet build -c Release
dotnet test
dotnet run --project tools/TeXSync.Fidelity -c Release -- check corpus/
```

Si tu cambio toca un formato, incluye en la propuesta el resultado del banco de fidelidad antes y después.

Para participar en el proyecto, consulta el [código de conducta](CODE_OF_CONDUCT.md). Si detectas una vulnerabilidad, sigue la [política de seguridad](SECURITY.md).
