using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>Un punto de partida para un archivo nuevo: con sus secciones y qué va en cada una, o en blanco.</summary>
/// <param name="Format">Extensión del archivo que crea: la de Word, LaTeX o PowerPoint.</param>
/// <param name="Create">Lo crea con ese título.</param>
internal sealed record Template(string Format, string Name, Func<string, Document> Create)
{
    public bool IsBlank { get; init; }
}

/// <summary>
/// Las plantillas de TeXSync. Las de Word y PowerPoint se escriben sobre un documento nuevo, con las mismas
/// operaciones que usa la ventana: salen con los estilos de siempre y se guardan por la misma ruta.
/// </summary>
internal static class Templates
{
    public static IReadOnlyList<Template> All { get; } =
    [
        new(DocumentFile.Word, "Práctica de laboratorio", Practice),
        new(DocumentFile.Word, "Tesis", Thesis),
        new(DocumentFile.Word, "Reporte técnico", Report),
        new(DocumentFile.Word, "En blanco", _ => DocxFile.New(DocumentFile.RegionalPage, DocumentFile.Language)) { IsBlank = true },
        new(DocumentFile.Latex, "Artículo", LatexArticle),
        new(DocumentFile.Latex, "Tesis", LatexThesis),
        new(DocumentFile.Latex, "Tarea con ecuaciones", LatexHomework),
        new(DocumentFile.Latex, "En blanco", LatexBlank) { IsBlank = true },
        new(DocumentFile.PowerPoint, "Avance de proyecto", Progress),
        new(DocumentFile.PowerPoint, "Defensa de tesis", Defense),
        new(DocumentFile.PowerPoint, "En blanco", _ => PptxFile.New(DocumentFile.Language)) { IsBlank = true },
    ];

    public static IReadOnlyList<Template> For(string format) => [.. All.Where(t => t.Format == format)];

    // Word.

    private static Document Practice(string title) => new Writer()
        .Say("Title", title)
        .Say("Subtitle", "Materia, grupo y nombres del equipo")
        .Say("Heading1", "Objetivo")
        .Say("Normal", "Escribe en una o dos líneas qué se va a medir o comprobar.")
        .Say("Heading1", "Material y equipo")
        .Table(["Material", "Cantidad"], ["Nombre del material", "1"], ["Nombre del equipo", "1"])
        .Say("Heading1", "Procedimiento")
        .Steps("Describe el primer paso.", "Describe el segundo paso.", "Describe el tercer paso.")
        .Say("Heading1", "Resultados")
        .Say("Normal", "Presenta aquí las mediciones, con sus unidades, y explica qué muestran.")
        .Table(["Prueba", "Medición", "Error"], ["1", string.Empty, string.Empty], ["2", string.Empty, string.Empty])
        .Say("Heading1", "Conclusiones")
        .Say("Normal", "Di si se cumplió el objetivo y qué cambiarías la próxima vez.")
        .Done();

    private static Document Report(string title) => new Writer()
        .Say("Title", title)
        .Say("Subtitle", "Autor, área y fecha")
        .Say("Heading1", "Resumen")
        .Say("Normal", "Cuenta en un párrafo el problema, lo que se hizo y el resultado principal.")
        .Say("Heading1", "Antecedentes")
        .Say("Normal", "Explica de dónde viene el problema y qué se sabía antes de empezar.")
        .Say("Heading1", "Desarrollo")
        .Say("Heading2", "Método")
        .Say("Normal", "Describe cómo se hizo, con el detalle suficiente para repetirlo.")
        .Say("Heading2", "Resultados")
        .Say("Normal", "Muestra los datos y qué significan.")
        .Table(["Concepto", "Valor", "Unidad"], ["Primer resultado", string.Empty, string.Empty], ["Segundo resultado", string.Empty, string.Empty])
        .Say("Heading1", "Recomendaciones")
        .Steps("Escribe la acción más importante.", "Escribe la siguiente.")
        .Done();

    private static Document Thesis(string title) => new Writer()
        .Say("Title", title)
        .Say("Subtitle", "Tesis para obtener el título de")
        .Say("Normal", "Nombre de la carrera")
        .Say("Subtitle", "Presenta")
        .Say("Normal", "Nombre de quien la presenta")
        .Say("Subtitle", "Asesor")
        .Say("Normal", "Nombre del asesor")
        .Say("Normal", "Institución, ciudad y fecha")
        .Contents()
        .Chapter("Introducción", "Presenta el tema, el problema y por qué importa.")
        .Say("Heading2", "Objetivos")
        .Say("Normal", "Escribe el objetivo general y los específicos.")
        .Chapter("Marco teórico", "Reúne los conceptos y los trabajos en los que se apoya la tesis.")
        .Chapter("Método", "Explica qué se hizo, con qué y en qué orden.")
        .Chapter("Resultados", "Muestra lo que se obtuvo y compáralo con lo esperado.")
        .Chapter("Conclusiones", "Responde a los objetivos y di qué queda por hacer.")
        .Done();

    /// <summary>Escribe un documento de Word de principio a fin, con las mismas operaciones que la ventana.</summary>
    private sealed class Writer
    {
        private Document _document = DocxFile.New(DocumentFile.RegionalPage, DocumentFile.Language);
        private TextPosition _at = new(BlockPath.Top(0), 0);

        /// <summary>El último párrafo ya tiene lo suyo: lo siguiente va en otro.</summary>
        private bool _full;

        private bool _contents;

        public Writer Say(string style, string text)
        {
            NextParagraph(style);
            Type(text);
            return this;
        }

        public Writer Steps(params string[] steps) => List(numbered: true, steps);

        public Writer List(bool numbered, params string[] steps)
        {
            NextParagraph("Normal");
            _document = _document.ToggleList(_at, _at, numbered);
            Type(steps[0]);
            foreach (var step in steps.Skip(1))
            {
                (_document, _at) = _document.SplitParagraph(_at);
                Type(step);
            }

            return this;
        }

        /// <summary>Una tabla con la primera fila en negrita.</summary>
        public Writer Table(params string[][] rows)
        {
            NextParagraph("Normal");
            var page = _document.Page!;
            (_document, var first) = _document.InsertTable(_at, rows.Length, rows[0].Length, new Length(page.Width.Emu - page.Margins.Left.Emu - page.Margins.Right.Emu));
            var table = first.Paragraph.Steps[..^3];
            for (var row = 0; row < rows.Length; row++)
            {
                for (var column = 0; column < rows[row].Length; column++)
                {
                    var cell = new TextPosition(new BlockPath([.. table, row, column, 0]), 0);
                    (_document, var end) = _document.InsertText(cell, rows[row][column]);
                    if (row == 0)
                    {
                        _document = _document.ToggleFormat(cell, end, FormatToggle.Bold);
                    }
                }
            }

            // El párrafo donde se puso queda vacío debajo de ella, para lo siguiente.
            _at = new TextPosition(BlockPath.Top(_document.Blocks.Length - 1), 0);
            _full = false;
            return this;
        }

        public Writer Contents()
        {
            NextParagraph("Normal");
            _document = _document.FormatParagraphs(_at, _at, (_, format) => format with { PageBreakBefore = true });
            (_document, _) = _document.InsertContents(_at);
            _at = new TextPosition(BlockPath.Top(_document.Blocks.Length - 1), 0);
            _full = false;
            _contents = true;
            return this;
        }

        /// <summary>Un capítulo, que empieza en otra página.</summary>
        public Writer Chapter(string title, string text)
        {
            NextParagraph("Heading1");
            _document = _document.FormatParagraphs(_at, _at, (_, format) => format with { PageBreakBefore = true });
            Type(title);
            return Say("Normal", text);
        }

        /// <summary>El índice se llena al final, con todos los capítulos en su página.</summary>
        public Document Done() => _contents ? ContentsTables.Update(_document) : _document;

        private void Type(string text)
        {
            (_document, _at) = _document.InsertText(_at, text);
            _full = true;
        }

        private void NextParagraph(string style)
        {
            if (_full)
            {
                (_document, _at) = _document.SplitParagraph(_at);
                _document = _document.RemoveList(_at, _at).FormatParagraphs(_at, _at, (_, _) => ParagraphFormat.None);
            }

            _document = _document.SetStyle(_at, _at, style);
            _full = false;
        }
    }

    // PowerPoint.

    private static Document Progress(string title) => Slides(
        title,
        ["Equipo y fecha"],
        ("Qué queremos lograr", ["Escribe el objetivo en una frase", "Di cómo sabrás que se cumplió"]),
        ("Lo que ya está hecho", ["Primer avance", "Segundo avance", "Tercer avance"]),
        ("Lo que encontramos", ["Presenta aquí el dato o la figura más importante"]),
        ("Lo que sigue", ["Próxima tarea y su fecha", "Qué hace falta para terminarla"]));

    private static Document Defense(string title) => Slides(
        title,
        ["Nombre de quien la presenta", "Asesor, institución y fecha"],
        ("El problema", ["Qué falta por resolver", "A quién le importa"]),
        ("Objetivos", ["Objetivo general", "Objetivos específicos"]),
        ("Método", ["Qué se hizo, con qué y en qué orden"]),
        ("Resultados", ["El resultado principal", "Cómo se compara con lo esperado"]),
        ("Conclusiones", ["Qué se logró", "Qué queda por hacer"]),
        ("Preguntas", ["Gracias"]));

    /// <summary>
    /// Se escribe como un documento, con un título por diapositiva, y se convierte en presentación igual que «Convertir en
    /// presentación» del panel Archivo.
    /// </summary>
    private static Document Slides(string title, string[] cover, params (string Title, string[] Lines)[] slides)
    {
        var writer = new Writer().Say("Title", title);
        foreach (var line in cover)
        {
            writer.Say("Subtitle", line);
        }

        foreach (var (heading, lines) in slides)
        {
            writer.Say("Heading1", heading).List(numbered: false, lines);
        }

        return DocumentFile.Converted(writer.Done());
    }

    // LaTeX.

    private const string Preamble =
        """
        \usepackage[T1]{fontenc}
        \usepackage[utf8]{inputenc}
        \usepackage[spanish]{babel}
        \usepackage{amsmath}
        \usepackage{graphicx}

        """;

    private static Document LatexBlank(string title) => Latex("article", string.Empty, title, null,
        """
        \section{Introducción}
        Escribe aquí.
        """);

    private static Document LatexArticle(string title) => Latex("article", Preamble, title, "Nombre del autor",
        """
        \begin{abstract}
        Cuenta en un párrafo el problema, lo que se hizo y el resultado principal.
        \end{abstract}

        \section{Introducción}
        Presenta el tema y qué aporta este trabajo.

        \section{Método}
        Describe cómo se hizo. La ecuación~\ref{eq:modelo} muestra cómo se escribe una fórmula numerada.
        \begin{equation}
        y(t) = K \left( 1 - e^{-t/\tau} \right)
        \label{eq:modelo}
        \end{equation}

        \section{Resultados}
        Muestra los datos y qué significan.

        \section{Conclusiones}
        Di qué se logró y qué queda por hacer.
        """);

    private static Document LatexHomework(string title) => Latex("article", Preamble, title, "Nombre, grupo y materia",
        """
        \section{Problema}
        Escribe el enunciado. Por ejemplo, resolver $ax^2 + bx + c = 0$.

        \section{Solución}
        Se divide entre $a$ y se completa el cuadrado.
        \begin{align}
        x^2 + \frac{b}{a}x &= -\frac{c}{a} \\
        \left( x + \frac{b}{2a} \right)^2 &= \frac{b^2 - 4ac}{4a^2}
        \end{align}
        Al despejar queda la fórmula general.
        \begin{equation}
        x = \frac{-b \pm \sqrt{b^2 - 4ac}}{2a}
        \end{equation}

        \section{Resultado}
        Escribe la respuesta con sus unidades.
        """);

    private static Document LatexThesis(string title) => Latex("report", Preamble, title, "Nombre de quien la presenta",
        """
        \tableofcontents

        \chapter{Introducción}
        Presenta el tema, el problema y por qué importa.

        \section{Objetivos}
        Escribe el objetivo general y los específicos.

        \chapter{Marco teórico}
        Reúne los conceptos y los trabajos en los que se apoya la tesis.

        \chapter{Método}
        Explica qué se hizo, con qué y en qué orden.

        \chapter{Resultados}
        Muestra lo que se obtuvo y compáralo con lo esperado.

        \chapter{Conclusiones}
        Responde a los objetivos y di qué queda por hacer.
        """);

    private static Document Latex(string kind, string packages, string title, string? author, string body)
    {
        var tex = new StringBuilder()
            .Append("\\documentclass{").Append(kind).Append("}\n")
            .Append(packages)
            .Append("\\title{").Append(Escape(title)).Append("}\n");
        if (author is not null)
        {
            tex.Append("\\author{").Append(author).Append("}\n");
        }

        tex.Append("\n\\begin{document}\n\\maketitle\n\n").Append(body).Append("\n\n\\end{document}\n");
        return LatexFile.Load(Encoding.UTF8.GetBytes(tex.Replace("\r\n", "\n").ToString()));
    }

    /// <summary>Un título escrito por la persona, con los caracteres que en LaTeX son órdenes como texto.</summary>
    private static string Escape(string text)
    {
        var escaped = new StringBuilder();
        foreach (var c in text)
        {
            escaped.Append(c switch
            {
                '\\' => "\\textbackslash{}",
                '~' => "\\textasciitilde{}",
                '^' => "\\textasciicircum{}",
                '&' or '%' or '$' or '#' or '_' or '{' or '}' => "\\" + c,
                _ => c.ToString(),
            });
        }

        return escaped.ToString();
    }
}
