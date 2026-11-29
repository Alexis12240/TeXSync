# TeXSync

Entorno nativo de edición documental WYSIWYG para Windows con núcleo en **Rust**, interfaz nativa en **WinUI 3 (C# .NET 8+)**, importación y exportación de **Word (`.docx`)** y **PowerPoint (`.pptx`)**, y vista previa **PDF** editable con exportación, colaboración P2P gratuita mediante **WebRTC + CRDTs**, modo offline local y descarga progresiva de paquetes.

## Estructura base del repositorio

```text
texsync/
├── AGENTS.md                              # Reglas vinculantes de arquitectura y CI (Día 0)
├── README.md                              # Resumen del proyecto
├── .gitignore                             # Reglas para Rust, C# .NET y LaTeX
└── docs/
    ├── architecture/
    │   └── TeXSync_Arquitectura.tex       # Especificación técnica maestra (LaTeX)
    ├── design/
    │   ├── DESIGN.md                      # Sistema de diseño "Calma Editorial" y prompt Stitch
    │   └── TeXSync_UI_Prototype.html      # Prototipo interactivo de interfaz
    └── adr/                               # Registro de Decisiones de Arquitectura (ADRs)
```

## Primer lote de Fase 1

El workspace Rust contiene los seis crates. La aplicación WinUI 3 permite editar texto en memoria y ver su proyección en Win2D a través del FFI v1 con FlatBuffers.

Para compilar en Windows x64, usa Rust estable con destino MSVC, Visual Studio Build Tools con C++ y el SDK de .NET 10. MSBuild compila y copia `texsync_core.dll` junto a la aplicación.

```powershell
cd desktop
dotnet build --configuration Release /warnaserror
dotnet test --configuration Release --no-build
.\TeXSync.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\TeXSync.App.exe
```

El esquema FlatBuffers se comparte entre Rust y C#. MSBuild genera C# durante la compilación. Para regenerar el código Rust tras cambiar el esquema, usa el comando `protocol` de `TeXSync.Tools.exe` con `flatc` 25.2.10.

## Primer lote de Fase 2

**Abrir texto de Office** importa el cuerpo de un `.docx` o el texto de un `.pptx` en el orden de sus diapositivas, con una línea en blanco entre ellas. **Exportar texto** genera un `.docx` o un `.pptx`. En la salida a PowerPoint, una línea en blanco separa las diapositivas y cada diapositiva contiene texto editable en formato 16:9. Los estilos, las imágenes y la estructura de tablas o diapositivas del documento importado quedan en el archivo original.

La **vista previa PDF** pagina el texto en A4. Haz clic en una línea para editar su contenido y usa los botones de página para recorrer el documento. **Exportar texto → Documento PDF** genera un PDF vectorial y seleccionable con la misma paginación. Este flujo utiliza la fuente Georgia de Windows y, si falta algún carácter en la fuente, conserva el archivo de destino y muestra el error.

## Inicio de Fase 3

El cuerpo de texto usa un CRDT dentro de `texsync-ir`. Las pruebas de `texsync-sync` bifurcan el mismo documento, aplican cambios a cada réplica y comprueban que converjan al intercambiar los cambios ausentes. El [ADR de convergencia](docs/adr/ADR-0002-convergencia-de-texto.md) registra el contrato en memoria.

## Verificación local

Desde la raíz de TeXSync, compila y ejecuta la herramienta local.

```text
dotnet build tools/TeXSync.Tools -c Release /warnaserror
.\tools\TeXSync.Tools\bin\Release\net10.0\TeXSync.Tools.exe verify
```

La herramienta comprueba la arquitectura, el protocolo generado, Cargo, Clippy, formato, dependencias y las pruebas de WinUI y del ABI. Usa Rust, .NET, `flatc` 25.2.10 y `cargo-deny` ya disponibles. Si alguna herramienta está fuera del PATH, indica su ruta con `--flatc` o `--cargo-deny`.

La [especificación técnica v1.2](docs/architecture/TeXSync_Arquitectura.tex) está disponible también en [PDF](docs/architecture/Texsync%20Arquitectura.pdf). Consulta [AGENTS.md](AGENTS.md) para las reglas de implementación y el [ADR del FFI v1](docs/adr/ADR-0001-contrato-binario-ffi-v1.md) para la decisión del puente Rust/C#.
