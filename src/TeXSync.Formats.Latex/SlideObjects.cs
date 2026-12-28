using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>El entorno <c>objeto</c> que comparten quien escribe y quien lee una presentación con diseño (ADR-0047).</summary>
internal static class SlideObjects
{
    /// <summary>Ocupa el sitio del número de la diapositiva mientras se escribe o se lee su texto.</summary>
    public const string NumberMark = "\uE0F1";

    /// <summary>La capa vacía de una diapositiva oculta.</summary>
    public const string HiddenFrame = "<beamer:0>";

    /// <summary>La primera línea de <see cref="Macros"/>.</summary>
    public const string FirstLine = "% Los objetos de las diapositivas:";

    /// <summary>La columna sin ancho que da su alto a cada fila de una tabla.</summary>
    public const string LastColumn = @"@{\hskip\tabcolsep}c@{}";

    private static readonly (SlideRole Role, string Name)[] Roles =
        [(SlideRole.Title, "titulo"), (SlideRole.Subtitle, "subtitulo"), (SlideRole.Body, "cuerpo"), (SlideRole.Footer, "pie"), (SlideRole.None, "texto")];

    public static string NameOf(SlideRole role) => Array.Find(Roles, r => r.Role == role).Name;

    public static SlideRole RoleOf(string? name) => Array.Find(Roles, r => r.Name == name) is { Name: not null } known ? known.Role : SlideRole.None;

    /// <summary>
    /// Un objeto se compone en una caja con el ancho que le queda dentro de sus márgenes y se dibuja en su sitio de la hoja, sin
    /// ocupar lugar. Las medidas van en puntos de PowerPoint (<c>bp</c>), desde la esquina de arriba a la izquierda.
    /// </summary>
    public const string Macros = """
        % Los objetos de las diapositivas: \begin{objeto}[aspecto]{x}{y}{ancho}{alto}, en puntos desde la esquina de arriba.
        \usefonttheme{serif}
        \setbeamertemplate{itemize items}{\hbox to\labelwidth{\textbullet\hfil}}
        \setbeamercolor{local structure}{fg=.}
        \setbeamercolor{item}{fg=.}
        \makeatletter
        \newsavebox{\objeto@caja}
        \pgfkeys{/objeto/.is family,/objeto,papel/.code={},letra/.store in=\objeto@letra,renglon/.store in=\objeto@renglon,
          color/.store in=\objeto@color,negrita/.code={\bfseries},cursiva/.code={\itshape},fuente/.code={#1},
          alinea/.is choice,alinea/izquierda/.code={},alinea/centro/.code={\let\objeto@alinea\centering},alinea/derecha/.code={\let\objeto@alinea\raggedleft},
          alinea/justificada/.code={\let\objeto@alinea\objeto@justifica},sincorte/.code={\objeto@anchotrue},
          vertical/.is choice,vertical/arriba/.code={},vertical/centro/.code={\def\objeto@ancla{west}\def\objeto@alto{.5}},vertical/abajo/.code={\def\objeto@ancla{south west}\def\objeto@alto{1}},
          margenes/.code args={#1 #2 #3 #4}{\def\objeto@izq{#1}\def\objeto@arr{#2}\def\objeto@der{#3}\def\objeto@aba{#4}},
          separacion/.store in=\objeto@separacion,sangria/.store in=\objeto@sangria,colgante/.store in=\objeto@colgante,
          relleno/.code={\objeto@rellena{relleno}{#1}\def\objeto@fondo{fill=objetorelleno}},hasta/.code={\objeto@rellena{hasta}{#1}},
          angulo/.code={\pgfmathsetmacro\objeto@angulo{90-(#1)}\edef\objeto@fondo{top color=objetorelleno,bottom color=objetohasta,shading angle=\objeto@angulo}},
          radial/.code={\def\objeto@fondo{inner color=objetorelleno,outer color=objetohasta}},opacidad/.store in=\objeto@opacidad,
          borde/.code={\objeto@rellena{borde}{#1}\def\objeto@linea{draw=objetoborde}},grosor/.store in=\objeto@grosor,
          linea/.is choice,linea/rayas/.code={\def\objeto@raya{dashed,}},linea/puntos/.code={\def\objeto@raya{dotted,}},
          flecha/.is choice,flecha/fin/.code={\def\objeto@punta{->,}},flecha/inicio/.code={\def\objeto@punta{<-,}},flecha/ambas/.code={\def\objeto@punta{<->,}},
          redondeo/.code={\def\objeto@trazo{[rounded corners=#1bp] (0,0) rectangle (\objeto@w,\objeto@h)}},
          elipse/.code={\def\objeto@trazo{(\objeto@w/2,\objeto@h/2) ellipse [x radius=\objeto@w/2,y radius=\objeto@h/2]}},
          trazo/.store in=\objeto@trazo,giro/.store in=\objeto@giro}
        \newif\ifobjeto@ancho
        \newcommand{\objeto@rellena}[2]{\definecolor{objeto#1}{HTML}{#2}}
        \newcommand{\objeto@justifica}{\leftskip\z@skip\rightskip\z@skip\parfillskip\@flushglue}
        \newcommand{\estiloobjeto}[2]{\pgfkeys{/objeto/#1/.style={#2}}}
        \newcommand{\nuevofondo}[2]{\long\expandafter\gdef\csname fondo@#1\endcsname{#2}}
        \newcommand{\fondo}[1]{\csname fondo@#1\endcsname}
        \newcommand{\alto}[1]{$\vcenter{\hbox{\rule{\z@}{#1bp}}}$}
        \newcommand{\celda}[3]{\setbox\z@\hbox{\parbox[t]{\hsize}{\@arrayparboxrestore\raggedright\strut #3\strut}}%
          \ifdim\dimexpr\ht\z@+\dp\z@>#2bp\parbox[c]{\hsize}{\unhbox\z@}\else\parbox[c][#2bp][#1]{\hsize}{\unhbox\z@}\fi}
        \newcommand{\sigue}{}
        \setbeamerfont{itemize/enumerate subbody}{size=\normalsize}\setbeamerfont{itemize/enumerate subsubbody}{size=\normalsize}
        \setbeamerfont{itemize subitem}{size=\normalsize}\setbeamerfont{itemize subsubitem}{size=\normalsize}
        \setbeamertemplate{itemize subitem}{\hbox to\labelwidth{--\hfil}}
        \newenvironment{objeto}[5][]{%
          \def\objeto@x{#2}\def\objeto@y{#3}\def\objeto@w{#4}\def\objeto@h{#5}%
          \def\objeto@letra{18}\def\objeto@renglon{21.6}\def\objeto@color{000000}\let\objeto@alinea\raggedright\objeto@anchofalse
          \def\objeto@ancla{north west}\def\objeto@alto{0}\def\objeto@izq{0}\def\objeto@arr{0}\def\objeto@der{0}\def\objeto@aba{0}%
          \def\objeto@separacion{0}\def\objeto@sangria{18}\def\objeto@colgante{18}\let\objeto@fondo\@empty\let\objeto@linea\@empty
          \let\objeto@raya\@empty\let\objeto@punta\@empty\def\objeto@grosor{0.75}\def\objeto@opacidad{1}\def\objeto@giro{0}%
          \def\objeto@trazo{(0,0) rectangle (\objeto@w,\objeto@h)}%
          \normalfont\pgfkeys{/objeto,#1}%
          \leftmargini\objeto@sangria bp\leftmarginii\leftmargini\leftmarginiii\leftmargini
          \def\@listi{\leftmargin\leftmargini\labelwidth\objeto@colgante bp\labelsep\z@\topsep\z@\partopsep\z@\parsep\z@\itemsep\objeto@separacion bp}%
          \let\@listI\@listi\def\@listii{\@listi\leftmargin\leftmarginii}\def\@listiii{\@listi\leftmargin\leftmarginiii}%
          \begin{lrbox}{\objeto@caja}\begin{minipage}[t]{\dimexpr\objeto@w bp-\objeto@izq bp-\objeto@der bp\relax}%
          \def\normalsize{\fontsize{\objeto@letra bp}{\objeto@renglon bp}\selectfont}\normalsize\color[HTML]{\objeto@color}\objeto@alinea
          \ifobjeto@ancho\rightskip-900bp plus 1fil\relax\fi
          \parindent\z@\parskip\objeto@separacion bp\lineskip\z@\lineskiplimit-.5\baselineskip
          \hrule height\z@\prevdepth.22\baselineskip
        }{\par\ifdim\prevdepth>-\@m\p@\kern\dimexpr.22\baselineskip-\prevdepth\relax\fi\end{minipage}\end{lrbox}%
          \par\nointerlineskip\vbox to\z@{\vss\hbox to\z@{\begin{tikzpicture}[remember picture,overlay,shift={([xshift=\objeto@x bp,yshift=-\objeto@y bp]current page.north west)},x=1bp,y=-1bp,>={Triangle[]}]
            \begin{scope}[rotate around={-\objeto@giro:(\objeto@w/2,\objeto@h/2)},transform shape]
            \edef\objeto@dibuja{\noexpand\path[\objeto@fondo,fill opacity=\objeto@opacidad,\objeto@punta\objeto@raya\objeto@linea,line width=\objeto@grosor bp]\objeto@trazo;}\objeto@dibuja
            \node[anchor=\objeto@ancla,inner sep=0pt,outer sep=0pt] at (\objeto@izq,{\objeto@arr+(\objeto@h-\objeto@arr-\objeto@aba)*\objeto@alto}) {\usebox{\objeto@caja}};
            \end{scope}\end{tikzpicture}\hss}}\nointerlineskip}
        \makeatother
        """;
}
