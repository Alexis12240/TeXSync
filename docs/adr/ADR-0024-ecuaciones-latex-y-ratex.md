# ADR-0024: Ecuaciones en LaTeX dibujadas con RaTeX

- **Estado:** Vigente. Amplía la [ADR-0020](ADR-0020-traductor-docx-hibrido.md) y cambia la frontera de `TeXSync.Rendering` de la [ADR-0019](ADR-0019-stack-dotnet-avalonia.md).
- **Fecha:** 2026-12-07. El punto 4 cambió el 2026-12-28 y el 5 es del 2026-12-29.

## Contexto

Las ecuaciones de Word (`m:oMath` y `m:oMathPara`, OMML) se conservaban como `PreservedInline`: se guardaban intactas pero se mostraban como texto plano y no se podían editar. TeXSync une LaTeX y Word sobre un mismo documento, así que una ecuación tiene que verse como fórmula y poder escribirse en LaTeX en ambos sentidos.

Dibujar matemáticas bien es un problema enorme: hay que tener métricas de fuentes matemáticas, delimitadores extensibles, matrices, entornos, acentos, límites y química. Escribir un motor propio llevaría meses y nunca cubriría todo lo que la gente escribe. Se compararon las bibliotecas libres utilizables desde .NET sin HTML ni WebView:

| Biblioteca | Motor | Cobertura | Estado |
| --- | --- | --- | --- |
| CSharpMath (y sus derivados para Avalonia) | Port de iosMath, C# | Subconjunto amplio de LaTeX | La versión estable es de 2021; el derivado para Avalonia 12 está abandonado y recomienda RaTeX. |
| XAML-Math / AvaloniaMath | Port de JMathTeX, C# | Subconjunto clásico | Última versión 2.1.0 (2023), para Avalonia 11. |
| **RaTeX** (`RaTeX`, `RaTeX.Avalonia`) | Rust, sobre la arquitectura, las tablas y las métricas de KaTeX | Más del 99,5 % de la sintaxis de KaTeX, con `\ce`/`\pu` (mhchem), entornos numerados y `\tag` | Activo (versión 0.1.16 de noviembre de 2026); enlaces .NET 1.0.0 para .NET 8 y 10 y Avalonia 12. |

Una prueba con fórmulas difíciles (`pmatrix`, `cases`, `aligned` con `\left[ … \right]`, `\overbrace`/`\underbrace`, acentos, `\mathbb`/`\mathcal`/`\mathfrak`, colores, `\ce`, `\binom`, raíces n-ésimas) dio en RaTeX el mismo resultado que TeX, con las fuentes de KaTeX.

## Decisión

1. **El modelo guarda LaTeX.** `Equation(string Latex, bool Display)` es un elemento en línea de `TeXSync.Model`. LaTeX es la representación común de los formatos: Word la traduce de y hacia OMML, y la futura vista LaTeX la escribe tal cual. `Display` indica una ecuación de bloque (`m:oMathPara`, `\[ … \]`): ocupa su propia línea, centrada. Como las imágenes, no tiene texto plano: para el cursor es un objeto.
2. **Word traduce OMML ↔ LaTeX en `TeXSync.Formats.Docx`.** El lector convierte cada `m:oMath` u `m:oMathPara` en LaTeX: fracciones, índices, raíces, n-arios, delimitadores, funciones, acentos, barras, llaves, matrices, `eqArr`, cajas y estilos de letra. Si encuentra algo que no sabe traducir, la ecuación queda como `PreservedInline`, como antes. Si la ecuación no cambió, se escriben sus bytes originales (huella de `Latex` y `Display`). Si cambió o es nueva, el escritor analiza el LaTeX y genera OMML. Lo que no sepa traducir lo escribe como texto lineal, sin perder caracteres.
3. **`TeXSync.Rendering` puede depender de `RaTeX` y `RaTeX.Avalonia`.** La maquetación llama a `Ratex.ParseAndLayout` desde cualquier hilo y obtiene una lista de dibujo en unidades em, con su ancho, altura y profundidad. Con eso se alinea la ecuación a la línea base del texto como un objeto en línea. Al dibujar, que ocurre siempre en el hilo de la interfaz, `PreparedDisplayList` prepara los glifos con las fuentes de KaTeX incluidas en el paquete. Los recursos preparados se guardan en una caché pequeña y se liberan en ese mismo hilo. Ningún otro módulo conoce RaTeX.
4. **Fallo controlado.** Si RaTeX no acepta una fórmula, se prueba otra vez con las órdenes de los paquetes corrientes (`siunitx`, `physics`, `unicode-math`, `glossaries`, `mathtools`...) cambiadas por las de siempre (`LatexPackages`, en el modelo). De lo que tampoco se conozca así se ve en rojo solo su nombre, y el resto de la fórmula se dibuja igual. Todo el código sale en rojo, como en KaTeX, solo cuando la fórmula está mal escrita o la biblioteca nativa no carga. El documento conserva siempre lo que escribió su autor. Word recibe la fórmula con las mismas órdenes cambiadas, así que al volver de Word ya no lleva las del paquete.
5. **Los espacios escritos se conservan.** Word guarda espacios dentro de sus fórmulas y en LaTeX son «\ ». `LatexText.TrimFormula` recorta una fórmula sin partir el último, y `Formula` pone un grupo vacío junto a los que RaTeX no sabe tratar: el que acaba la fórmula y los que rodean un signo. El LaTeX del documento no cambia. Una fórmula entre texto más ancha que su renglón se corta detrás de un signo, como en Word.

## Consecuencias

- `ArchitectureTests` permite a `TeXSync.Rendering` depender de `RaTeX` y `RaTeX.Avalonia`, además del modelo y Avalonia.
- Se añade una biblioteca nativa (`ratex_ffi`, unos 3 MB) para win-x64, osx-x64, osx-arm64, linux-x64 y linux-arm64. No hay versión para Windows ARM64 y su autor no ha probado macOS ni Linux. Si hace falta otra plataforma, el motor en Rust se puede compilar a partir de su código fuente (MIT).
- Los enlaces .NET los mantiene una sola persona. Si se abandonan, el riesgo está acotado: el modelo solo guarda LaTeX y RaTeX se usa en una sola clase de `TeXSync.Rendering`, así que el motor se puede sustituir sin tocar formatos ni el modelo.
- El LaTeX que produce Word no es idéntico al que escribiría una persona. La traducción OMML → LaTeX → OMML tiene que conservar la estructura, no los bytes. Los bytes solo se conservan si la ecuación no se edita.
