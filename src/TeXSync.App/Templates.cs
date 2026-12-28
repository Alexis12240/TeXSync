using System.Globalization;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>Un punto de partida para un archivo nuevo: con sus secciones y qué va en cada una, o en blanco.</summary>
/// <param name="Format">Extensión del archivo que crea: la de Word, LaTeX o PowerPoint.</param>
/// <param name="Category">El grupo en el que se enseña.</param>
/// <param name="Detail">Qué trae, en una línea.</param>
/// <param name="Create">Lo crea con ese título.</param>
internal sealed record Template(string Format, string Name, string Category, string Detail, Func<string, Document> Create)
{
    public bool IsBlank { get; init; }

    /// <summary>La guardó quien usa la app (<see cref="MyTemplates"/>).</summary>
    public bool IsMine { get; init; }
}

/// <summary>
/// Las plantillas de TeXSync. Cada una es un archivo de su formato, en la carpeta Plantillas, con marcas donde van el título,
/// el autor y la fecha.
/// </summary>
internal static class Templates
{
    public const string Start = "En blanco y las tuyas";
    private const string School = "Escuela";
    private const string Research = "Titulación e investigación";
    private const string Work = "Trabajo";
    private const string Personal = "Personal";

    /// <summary>La gráfica de ejemplo de las de LaTeX, que va en un archivo aparte.</summary>
    private const string Chart = "grafica.png";

    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-MX");

    public static IReadOnlyList<Template> All { get; } =
    [
        new(DocumentFile.Word, "En blanco", Start, "Una hoja vacía", _ => DocxFile.New(DocumentFile.RegionalPage, DocumentFile.Language)) { IsBlank = true },
        Own("apa-7.docx", "Trabajo en APA 7", School, "Portada, citas, tabla y referencias de la 7.ª edición"),
        Own("practica-de-laboratorio.docx", "Práctica de laboratorio", School, "Datos del equipo, material, mediciones, gráfica y conclusiones"),
        Own("ensayo.docx", "Ensayo", School, "Tesis, argumentos, cita larga y referencias"),
        Own("tesis.docx", "Tesis", Research, "Portada, índices, capítulos numerados y apéndice"),
        Own("residencia-profesional.docx", "Residencia profesional", Research, "Reporte final con portada, índices y capítulos"),
        Own("protocolo-de-investigacion.docx", "Protocolo de investigación", Research, "Problema, hipótesis, método, cronograma y presupuesto"),
        Own("articulo-a-dos-columnas.docx", "Artículo a dos columnas", Research, "Resumen, ecuación numerada, tabla, figura y referencias"),
        Own("reporte-tecnico.docx", "Reporte técnico", Work, "Portada, contenido, tablas, figura y recomendaciones"),
        Own("propuesta-de-proyecto.docx", "Propuesta de proyecto", Work, "Problema, solución, plan de trabajo y presupuesto"),
        Own("minuta-de-reunion.docx", "Minuta de reunión", Work, "Orden del día, acuerdos y tareas"),
        Own("manual-de-uso.docx", "Manual de uso", Work, "Pasos, avisos, fallas comunes y mantenimiento"),
        Own("carta-formal.docx", "Carta formal", Personal, "Remitente, destinatario, asunto y firma"),
        Own("curriculum.docx", "Currículum", Personal, "Una página con experiencia, formación y habilidades"),
        Own("en-blanco.tex", "En blanco", Start, "Lo mínimo para empezar") with { IsBlank = true },
        Own("practica-de-laboratorio.tex", "Práctica de laboratorio", School, "Material, mediciones, análisis con ecuaciones y gráfica", Chart),
        Own("tarea-con-ecuaciones.tex", "Tarea con ecuaciones", School, "Enunciados, soluciones y fórmulas numeradas"),
        Own("tesis.tex", "Tesis", Research, "Portada, índices, capítulos, bibliografía y apéndice", Chart),
        Own("articulo.tex", "Artículo", Research, "Resumen, ecuación, tabla, figura y referencias", Chart),
        Own("articulo-a-dos-columnas.tex", "Artículo a dos columnas", Research, "El mismo contenido, en dos columnas", Chart),
        Own("reporte-tecnico.tex", "Reporte técnico", Work, "Portada, índice, tabla, figura y recomendaciones", Chart),
        Own("presentacion.tex", "Presentación", Work, "Diapositivas con Beamer: tabla, ecuación y figura", Chart),
        Own("carta-formal.tex", "Carta formal", Personal, "Remitente, destinatario, asunto y firma"),
        Own("curriculum.tex", "Currículum", Personal, "Una página con experiencia, formación y habilidades"),
        new(DocumentFile.PowerPoint, "En blanco", Start, "Una diapositiva de título", _ => PptxFile.New(DocumentFile.Language)) { IsBlank = true },
        Own("exposicion-de-clase.pptx", "Exposición de clase", School, "Pregunta inicial, idea principal, ejemplo y fuentes"),
        Own("defensa-de-tesis.pptx", "Defensa de tesis", Research, "Problema, objetivos, método, resultados y conclusiones"),
        Own("avance-de-proyecto.pptx", "Avance de proyecto", Work, "Resumen, tareas, cronograma, riesgos y próximos pasos"),
        Own("propuesta.pptx", "Propuesta de proyecto", Work, "Oportunidad, solución, etapas, costo y siguientes pasos"),
        Own("informe-de-resultados.pptx", "Informe de resultados", Work, "Indicadores, gráficas, hallazgos y recomendaciones"),
    ];

    /// <summary>Las de ese formato: primero en blanco y las propias.</summary>
    public static IReadOnlyList<Template> For(string format) => [.. All.Where(t => t.IsBlank).Concat(MyTemplates.All()).Concat(All.Where(t => !t.IsBlank)).Where(t => t.Format == format)];

    /// <summary>Un documento nuevo a partir de una plantilla, con su título, su autor y la fecha de hoy.</summary>
    /// <param name="files">Las imágenes de una de LaTeX que no están en <paramref name="directory"/>.</param>
    internal static Document Fill(byte[] content, string format, string? directory, string title, Dictionary<string, ReadOnlyMemory<byte>>? files = null)
    {
        // Mientras nadie diga cómo se llama, el nombre es el del usuario de Windows, que no es para una portada.
        var author = Settings.UserName is { Length: > 0 } name && name != Environment.UserName ? name : string.Empty;
        var document = DocumentFile.FromTemplate(content, format, directory, new Dictionary<string, string>
        {
            ["[Título]"] = title,
            ["[Autor]"] = author.Length > 0 ? author : "Nombre del autor",
            ["[Fecha]"] = DateTime.Today.ToString("d 'de' MMMM 'de' yyyy", Spanish),
        }, files);
        return document with { Info = document.Info with { Title = title, Author = author } };
    }

    private static Template Own(string file, string name, string category, string detail, params string[] images)
    {
        var format = Path.GetExtension(file);
        return new Template(format, name, category, detail, title => Fill(Read(file), format, null, title, images.ToDictionary(i => i, i => (ReadOnlyMemory<byte>)Read(i))));
    }

    private static byte[] Read(string file)
    {
        using var stream = typeof(Templates).Assembly.GetManifestResourceStream("Plantillas." + file) ?? throw new InvalidOperationException($"Falta la plantilla {file}.");
        var content = new byte[stream.Length];
        stream.ReadExactly(content);
        return content;
    }
}
