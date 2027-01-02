using System.Collections.Frozen;

namespace TeXSync.Formats.Latex;

// Lo que se ofrece al escribir, como datos: cómo se escribe cada orden (el cursor queda en «|») y para qué sirve.
public static partial class LatexCompletion
{
    private static readonly (string Name, string Code, string Use)[] CommonCommands =
    [
        ("section", "section{|}", "Título de sección"), ("subsection", "subsection{|}", "Título de apartado"), ("subsubsection", "subsubsection{|}", "Título de subapartado"),
        ("chapter", "chapter{|}", "Título de capítulo (report y book)"), ("part", "part{|}", "Título de parte"), ("paragraph", "paragraph{|}", "Título dentro del párrafo"),
        ("begin", "begin{|}", "Abre un entorno"), ("end", "end{|}", "Cierra un entorno"), ("item", "item |", "Un punto de la lista"),
        ("textbf", "textbf{|}", "Negrita"), ("textit", "textit{|}", "Cursiva"), ("emph", "emph{|}", "Énfasis"), ("underline", "underline{|}", "Subrayado"), ("texttt", "texttt{|}", "Letra de código"),
        ("textsc", "textsc{|}", "Versalitas"), ("textsuperscript", "textsuperscript{|}", "Superíndice"), ("textsubscript", "textsubscript{|}", "Subíndice"), ("textcolor", "textcolor{|}{}", "Texto de un color"),
        ("label", "label{|}", "Da nombre a algo para citarlo"), ("ref", "ref{|}", "Número de lo que tiene esa etiqueta"), ("eqref", "eqref{|}", "Número de una ecuación, entre paréntesis"), ("pageref", "pageref{|}", "Página de una etiqueta"),
        ("autoref", "autoref{|}", "«Figura 1», con su palabra"), ("cref", "cref{|}", "«figura 1», con su palabra"), ("Cref", "Cref{|}", "«Figura 1», al empezar la frase"), ("nameref", "nameref{|}", "El título de esa etiqueta"),
        ("cite", "cite{|}", "Cita una fuente"), ("citep", "citep{|}", "Cita entre paréntesis"), ("citet", "citet{|}", "Cita con el autor en el texto"), ("parencite", "parencite{|}", "Cita entre paréntesis"), ("textcite", "textcite{|}", "Cita con el autor en el texto"),
        ("autocite", "autocite{|}", "Cita, según el estilo"), ("nocite", "nocite{|}", "Fuente en la lista sin citarla"), ("bibliography", "bibliography{|}", "Lista de fuentes, de un .bib"), ("bibliographystyle", "bibliographystyle{|}", "Estilo de la lista de fuentes"),
        ("addbibresource", "addbibresource{|}", "El .bib del documento"), ("printbibliography", "printbibliography", "Lista de fuentes"), ("bibitem", "bibitem{|}", "Una fuente escrita a mano"),
        ("includegraphics", "includegraphics[width=0.7\\linewidth]{|}", "Pone una imagen"), ("caption", "caption{|}", "Pie de una figura o una tabla"), ("centering", "centering", "Centra lo que sigue"),
        ("input", "input{|}", "Trae otro archivo"), ("include", "include{|}", "Trae otro archivo en página nueva"), ("includepdf", "includepdf[pages=-]{|}", "Pone las páginas de un PDF"),
        ("footnote", "footnote{|}", "Nota al pie"), ("href", "href{|}{}", "Vínculo con su texto"), ("url", "url{|}", "Dirección web"), ("enquote", "enquote{|}", "Entre comillas"),
        ("usepackage", "usepackage{|}", "Carga un paquete"), ("documentclass", "documentclass{|}", "La clase del documento"), ("newcommand", "newcommand{\\|}{}", "Define una orden"), ("renewcommand", "renewcommand{\\|}{}", "Cambia una orden"),
        ("title", "title{|}", "El título"), ("author", "author{|}", "Quién lo escribe"), ("date", "date{|}", "La fecha"), ("maketitle", "maketitle", "Pone el título"), ("today", "today", "La fecha de hoy"),
        ("tableofcontents", "tableofcontents", "Índice"), ("listoffigures", "listoffigures", "Índice de figuras"), ("listoftables", "listoftables", "Índice de tablas"), ("appendix", "appendix", "Empiezan los apéndices"),
        ("newpage", "newpage", "Página nueva"), ("clearpage", "clearpage", "Página nueva, con las figuras pendientes antes"), ("vspace", "vspace{|}", "Espacio vertical"), ("hspace", "hspace{|}", "Espacio horizontal"),
        ("multicolumn", "multicolumn{|}{c}{}", "Une columnas de una tabla"), ("multirow", "multirow{|}{*}{}", "Une filas de una tabla"), ("hline", "hline", "Raya de una tabla"), ("toprule", "toprule", "Raya de arriba"),
        ("midrule", "midrule", "Raya del medio"), ("bottomrule", "bottomrule", "Raya de abajo"), ("cline", "cline{|}", "Raya de unas columnas"), ("cmidrule", "cmidrule(lr){|}", "Raya fina de unas columnas"),
        ("frac", "frac{|}{}", "Fracción"), ("dfrac", "dfrac{|}{}", "Fracción grande"), ("tfrac", "tfrac{|}{}", "Fracción pequeña"), ("sqrt", "sqrt{|}", "Raíz"), ("binom", "binom{|}{}", "Combinaciones"),
        ("sum", "sum_{|}^{}", "Suma"), ("prod", "prod_{|}^{}", "Producto"), ("int", "int_{|}^{}", "Integral"), ("lim", "lim_{|}", "Límite"), ("left", "left( | \\right)", "Paréntesis que crecen"),
        ("vec", "vec{|}", "Vector"), ("hat", "hat{|}", "Con acento circunflejo"), ("bar", "bar{|}", "Con raya encima"), ("dot", "dot{|}", "Derivada con punto"), ("ddot", "ddot{|}", "Segunda derivada con puntos"), ("tilde", "tilde{|}", "Con tilde"),
        ("overline", "overline{|}", "Raya encima"), ("overbrace", "overbrace{|}^{}", "Llave encima"), ("underbrace", "underbrace{|}_{}", "Llave debajo"), ("overset", "overset{|}{}", "Algo encima"), ("underset", "underset{|}{}", "Algo debajo"),
        ("mathbf", "mathbf{|}", "Negrita en fórmulas"), ("mathrm", "mathrm{|}", "Letra recta en fórmulas"), ("mathbb", "mathbb{|}", "Letra de conjuntos"), ("mathcal", "mathcal{|}", "Letra caligráfica"), ("mathfrak", "mathfrak{|}", "Letra gótica"),
        ("boldsymbol", "boldsymbol{|}", "Símbolo en negrita"), ("text", "text{|}", "Texto dentro de una fórmula"), ("operatorname", "operatorname{|}", "Nombre de función"), ("boxed", "boxed{|}", "Fórmula en un marco"),
        ("SI", "SI{|}{}", "Número con unidad"), ("qty", "qty{|}{}", "Número con unidad"), ("si", "si{|}", "Unidad"), ("unit", "unit{|}", "Unidad"), ("num", "num{|}", "Número"), ("ce", "ce{|}", "Fórmula química"),
        ("frametitle", "frametitle{|}", "Título de la diapositiva"), ("usetheme", "usetheme{|}", "Tema de la presentación"), ("pause", "pause", "Lo que sigue sale después"), ("note", "note{|}", "Nota del orador"),
    ];

    /// <summary>Los entornos que se ofrecen con su contenido; los demás van con una línea para escribir.</summary>
    private static readonly (string Name, string Arguments, string Body, string Use)[] CommonEnvironments =
    [
        ("itemize", "", "\\item |", "Lista con viñetas"), ("enumerate", "", "\\item |", "Lista numerada"), ("description", "", "\\item[|] ", "Lista de términos"),
        ("equation", "", "|", "Ecuación con número"), ("equation*", "", "|", "Ecuación sin número"), ("align", "", "| &=  \\\\", "Ecuaciones alineadas"), ("align*", "", "| &=  \\\\", "Ecuaciones alineadas, sin número"), ("gather", "", "|", "Ecuaciones centradas"),
        ("figure", "[ht]", "\\centering\n\\includegraphics[width=0.7\\linewidth]{|}\n\\caption{}\n\\label{fig:}", "Imagen con su pie"),
        ("table", "[ht]", "\\centering\n\\caption{|}\n\\label{tab:}\n\\begin{tabular}{ll}\n  \\hline\n   &  \\\\\n  \\hline\n\\end{tabular}", "Tabla con su título"),
        ("tabular", "{ll}", "| &  \\\\", "Filas y columnas"), ("tabularx", "{\\linewidth}{lX}", "| &  \\\\", "Tabla del ancho que se diga"), ("longtable", "{ll}", "| &  \\\\", "Tabla de varias páginas"),
        ("center", "", "|", "Centrado"), ("quote", "", "|", "Cita aparte"), ("abstract", "", "|", "Resumen"), ("minipage", "{0.48\\linewidth}", "|", "Una columna dentro de la página"), ("multicols", "{2}", "|", "Texto en columnas"),
        ("subfigure", "{0.48\\linewidth}", "\\centering\n\\includegraphics[width=\\linewidth]{|}\n\\caption{}", "Una de varias imágenes"), ("wrapfigure", "{r}{0.4\\linewidth}", "\\centering\n\\includegraphics[width=\\linewidth]{|}\n\\caption{}", "Imagen con el texto alrededor"),
        ("matrix", "", "| &  \\\\\n & ", "Matriz sin paréntesis"), ("pmatrix", "", "| &  \\\\\n & ", "Matriz entre paréntesis"), ("bmatrix", "", "| &  \\\\\n & ", "Matriz entre corchetes"), ("vmatrix", "", "| &  \\\\\n & ", "Determinante"), ("cases", "", "| & \\text{si } \\\\\n & \\text{si }", "Por casos"),
        ("frame", "{}", "|", "Diapositiva"), ("columns", "", "\\begin{column}{0.48\\textwidth}\n  |\n\\end{column}\n\\begin{column}{0.48\\textwidth}\n  \n\\end{column}", "Dos columnas en una diapositiva"), ("block", "{}", "|", "Recuadro con título"),
        ("tikzpicture", "", "|", "Dibujo hecho con código"), ("lstlisting", "", "|", "Código de programa"), ("verbatim", "", "|", "Texto tal cual"), ("theorem", "", "|", "Teorema"), ("proof", "", "|", "Demostración"),
        ("thebibliography", "{99}", "\\bibitem{|} ", "Fuentes escritas a mano"), ("document", "", "|", "El cuerpo del documento"),
    ];

    private static readonly FrozenDictionary<string, string> PackageUses = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["amsmath"] = "Ecuaciones", ["amssymb"] = "Símbolos de matemáticas", ["amsthm"] = "Teoremas", ["mathtools"] = "Más para ecuaciones", ["graphicx"] = "Imágenes", ["booktabs"] = "Tablas con líneas de libro", ["hyperref"] = "Vínculos",
        ["cleveref"] = "Referencias con su palabra", ["siunitx"] = "Números con unidades", ["tikz"] = "Dibujos con código", ["pgfplots"] = "Gráficas", ["circuitikz"] = "Circuitos", ["float"] = "Figuras justo donde se ponen", ["caption"] = "Pies de figuras y tablas",
        ["subcaption"] = "Varias imágenes en una figura", ["geometry"] = "Márgenes y papel", ["babel"] = "Idioma", ["fontenc"] = "Codificación de la letra", ["inputenc"] = "Codificación del archivo", ["fontspec"] = "Letras del equipo (XeLaTeX y LuaLaTeX)",
        ["biblatex"] = "Citas y bibliografía", ["natbib"] = "Citas de autor y año", ["csquotes"] = "Comillas", ["xcolor"] = "Colores", ["enumitem"] = "Listas a medida", ["fancyhdr"] = "Encabezados y pies", ["setspace"] = "Espacio entre líneas",
        ["titlesec"] = "Aspecto de los títulos", ["multirow"] = "Celdas de varias filas", ["tabularx"] = "Tablas del ancho que se diga", ["longtable"] = "Tablas de varias páginas", ["multicol"] = "Columnas", ["listings"] = "Código de programas", ["minted"] = "Código de programas en color",
        ["mhchem"] = "Química", ["pdfpages"] = "Páginas de otros PDF", ["lipsum"] = "Texto de relleno", ["wrapfig"] = "Imágenes con texto alrededor", ["microtype"] = "Mejor reparto de las letras", ["parskip"] = "Espacio entre párrafos en vez de sangría",
        ["algorithm2e"] = "Algoritmos", ["tcolorbox"] = "Recuadros", ["appendix"] = "Apéndices", ["makeidx"] = "Índice alfabético", ["ulem"] = "Subrayados y tachado", ["bm"] = "Símbolos en negrita",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> ClassUses = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["article"] = "Artículo o tarea", ["report"] = "Informe o tesis, con capítulos", ["book"] = "Libro", ["beamer"] = "Presentación", ["letter"] = "Carta", ["IEEEtran"] = "Artículo de la IEEE", ["memoir"] = "Libro a medida",
        ["scrartcl"] = "Artículo de KOMA-Script", ["scrreprt"] = "Informe de KOMA-Script", ["scrbook"] = "Libro de KOMA-Script", ["standalone"] = "Una figura suelta", ["elsarticle"] = "Artículo de Elsevier", ["amsart"] = "Artículo de la AMS",
    }.ToFrozenDictionary(StringComparer.Ordinal);
}
