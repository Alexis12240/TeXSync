# Seleccionar y copiar en un PDF: cómo va

Rama `seleccion-de-pdf`, hecha sobre `preliminar-17`. El porqué de cada decisión está en la [ADR-0050](adr/ADR-0050-leer-las-paginas-de-un-pdf.md). Borra esta nota al unir la rama.

## Qué cambia

- La selección es una sola figura, también en matrices, fracciones y tablas.
- Al arrastrar, el ratón se queda en su columna.
- Se copian párrafos enteros, sin palabras cortadas, con los acentos bien y las tablas con tabuladores. «Traer a mi documento» usa ese mismo texto.

## Dónde está

| Archivo | Qué hace |
| --- | --- |
| `src/TeXSync.Rendering/PdfReading*.cs` | Ordena las letras de una página: columnas, renglones, celdas y párrafos. Da el texto, los rectángulos y la letra bajo el ratón. |
| `src/TeXSync.Rendering/PdfView.Text.cs` | La selección en pantalla. |
| `src/TeXSync.Pdfium/PdfPage.cs` | Línea base y tamaño de cada letra. |
| `tests/TeXSync.Tests/PdfReadingTests.cs` | Las pruebas de lo anterior. |

## Compilar y probar

Hace falta el SDK de .NET 10.

```text
dotnet build -c Release
dotnet test
dotnet run --project src/TeXSync.App -- documento.pdf
```

En Linux fallan 45 pruebas que ya fallaban en `preliminar-17`; ninguna es de este cambio.

## Qué falta

- Probarlo en Windows: escala de pantalla de 125 y 150 %, y pegar en Word.
- Probarlo con artículos reales a dos columnas. Solo se ha probado con PDF de LaTeX hechos para esto y con un informe largo de LibreOffice.
- Pasar el corpus por `TeXSync.Fidelity` y `TeXSync.Render`, como pide `AGENTS.md`.

Ideas para después, sin empezar:

- Copiar las fórmulas como LaTeX. Hoy salen como signos sueltos.
- Que buscar encuentre una palabra partida por un guion.
- Unir un párrafo que una figura parte en dos.
