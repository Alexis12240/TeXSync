# ADR-0019: Reescritura en C# .NET 10 con Avalonia y fidelidad por fragmentos originales

- **Estado:** Vigente. Sustituye a las ADR 0001 a 0018 (stack Rust + WinUI 3).
- **Fecha:** 2026-12-07

## Contexto

El núcleo Rust de 6 *crates* ocupaba 1,6 GB en `target/` solo con los builds debug y release (medido el 2026-12-07; 38 s y 76 s en frío). Con Clippy y pruebas en Windows crecía a varios GB, y cada cambio exigía recompilar antes de verlo. Además, la interfaz WinUI 3 limitaba el proyecto a Windows y el puente FFI con FlatBuffers duplicaba cada tipo en dos lenguajes.

Se evaluó Zig para el núcleo. Se descartó por ahora: en diciembre de 2026 va en la versión 0.16, sin 1.0 y con cambios incompatibles en cada versión, no tiene librerías de Word ni PowerPoint, y la interfaz seguiría necesitando otro lenguaje y un puente FFI.

## Decisión

1. **Todo en C# .NET 10.** Un solo lenguaje, sin FFI. Native AOT para el ejecutable distribuido.
2. **Interfaz Avalonia** (Skia), nativa y multiplataforma, sin HTML ni WebView. Íconos Material Symbols; editor de código con OpenMono.
3. **Modelo documental inmutable** en `TeXSync.Model`, sin dependencias. Cada nodo importado lleva `Origin(Key, Fingerprint)`.
4. **Fidelidad por fragmentos originales.** `TeXSync.Formats.Docx` lee `document.xml` en streaming con `XmlReader` y guarda, por nodo, rangos de caracteres sobre el texto original (sin DOM). Al guardar, un nodo cuya huella no cambió se copia byte a byte; uno editado se regenera conservando su etiqueta de apertura (rsid, paraId) y sus propiedades no modeladas. Las demás partes del paquete se copian sin tocar.
5. **El SDK oficial de OpenXML se usa como validador independiente**, no como lector: su DOM carga el documento completo en memoria y reserializa el XML, lo que impide la copia byte a byte.

## Consecuencias

- Compilar todo ocupa ~50 MB en `artifacts/` y tarda segundos; Hot Reload con `dotnet watch`.
- Un Word de 1.000 páginas abre en ~0,2 s con ~27 MB de memoria administrada.
- Primera medición con 130 `.docx` reales del corpus de pruebas de Apache POI: 116 de 116 válidos sin pérdidas. Los 16 restantes están dañados, cifrados o traen una DTD insegura, y se rechazan; el SDK oficial tampoco los abre.
- Las tablas, los hipervínculos, los campos, las ecuaciones y los cambios controlados se conservan pero aún no se editan. Ampliar lo editable es trabajo medible con el banco de fidelidad.
- Crear un `.docx` desde cero llega con las vistas bidireccionales (paso 2).
