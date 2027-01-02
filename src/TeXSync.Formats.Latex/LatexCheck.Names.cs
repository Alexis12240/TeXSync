using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace TeXSync.Formats.Latex;

public static partial class LatexCheck
{
    /// <summary>Órdenes conocidas además de las que entiende el lector: una parecida a alguna de estas, y que no es ninguna, está mal escrita.</summary>
    private const string MoreCommands =
        """
        documentclass begin end maketitle author thanks and today item label ref eqref pageref autoref nameref cref Cref cpageref vref cite citep citet citealt citealp citeauthor citeyear citeyearpar
        parencite textcite footcite autocite fullcite nocite supercite footnote footnotemark footnotetext marginpar marginnote caption captionof subcaption subcaptionbox subfloat subref includegraphics includepdf hline cline toprule midrule bottomrule
        cmidrule addlinespace specialrule multicolumn multirow tabularnewline arraystretch arraybackslash newcolumntype cellcolor rowcolor columncolor makecell thead arrayrulewidth endhead endfirsthead endfoot endlastfoot extracolsep
        newcommand renewcommand providecommand newenvironment renewenvironment newtheorem newcounter newlength newsavebox newif newtoks newcount newdimen newbox usebox savebox sbox NewDocumentCommand RenewDocumentCommand NewDocumentEnvironment DeclareDocumentCommand
        DeclarePairedDelimiter DeclareMathSymbol DeclareUnicodeCharacter DeclareMathAlphabet DeclareSymbolFont DeclareFontFamily DeclareFontShape DeclareCaptionFormat DeclareCaptionLabelFormat DeclareGraphicsExtensions DeclareGraphicsRule DeclareSIUnit DeclareAcronym newacronym newglossaryentry printglossary printglossaries makeglossaries makeindex printindex
        gls glspl Gls Glspl acrshort acrlong acrfull acronym addbibresource printbibliography bibitem bibliography include includeonly input url path href nolinkurl hyperref hypertarget hyperlink phantomsection texorpdfstring
        clearpage linebreak pagebreak hspace vspace stretch vfill hfill rule parbox makebox framebox raisebox fbox mbox hbox vbox vtop fcolorbox colorbox resizebox scalebox rotatebox reflectbox textcolor pagecolor nopagecolor definecolor
        textbf textit textsl textsc textsf texttt textrm textup textmd textnormal emph underline textwidth textheight linewidth columnwidth paperwidth paperheight oddsidemargin evensidemargin topmargin headheight headsep footskip marginparwidth hoffset voffset
        tableofcontents listoffigures listoftables listofalgorithms lstlistoflistings lstlisting lstinputlisting lstinline lstset lstdefinestyle lstdefinelanguage lstlistingname inputminted mintinline usemintedstyle setminted verb verbatiminput
        parindent parskip baselineskip baselinestretch topskip abovecaptionskip belowcaptionskip floatsep textfloatsep intextsep abovedisplayskip belowdisplayskip abovedisplayshortskip belowdisplayshortskip itemsep topsep parsep labelsep labelwidth leftmargin rightmargin listparindent itemindent tabcolsep arraycolsep fboxsep fboxrule jot
        settowidth settoheight settodepth widthof heightof thepage thesection thesubsection thesubsubsection thechapter thefigure thetable theequation thefootnote theenumi theenumii theenumiii labelitemi labelitemii labelenumi labelenumii arabic roman Roman alph Alph fnsymbol value numberwithin counterwithin counterwithout
        figurename tablename contentsname listfigurename listtablename refname bibname abstractname appendixname indexname chaptername partname proofname chaptermark sectionmark subsectionmark leftmark rightmark headrulewidth footrulewidth markboth
        titleformat titlespacing titlerule titlelabel setlist setenumerate setitemize setdescription titlecontents dottedcontents contentspage contentslabel contentsmargin contentsuse contentsfinish thecontentslabel thecontentspage filcenter filright filleft fillast filinner filouter titleline titleclass assignpagestyle sectionfont chapterfont allsectionsfont setcounter addtocounter setlength addtolength
        frame frametitle framesubtitle usetheme usecolortheme usefonttheme useinnertheme useoutertheme setbeamertemplate setbeamercolor setbeamerfont setbeamercovered setbeameroption usebeamertemplate usebeamercolor usebeamerfont titlepage subtitle institute logo titlegraphic insertframenumber inserttotalframenumber insertshorttitle insertshortauthor
        pause onslide only uncover visible invisible alt temporal alert structure column columns note inserttitle insertauthor insertdate insertinstitute insertsection insertsubsection AtBeginSection AtBeginSubsection
        selectlanguage foreignlanguage setdefaultlanguage setmainlanguage setotherlanguage setotherlanguages languagename babelprovide shorthandoff shorthandon deactivatequoting spanishdecimal decimalpoint decimalcomma captionsspanish addto extrasspanish datespanish lefthyphenmin righthyphenmin hyphenation
        setmainfont setsansfont setmonofont setmathfont newfontfamily renewfontfamily providefontfamily setfontfamily newfontface renewfontface providefontface setfontface setboldmathrm setmathrm setmathsf setmathtt newfontlanguage newfontscript newfontfeature IfFontExistsTF IfFontExistsT IfFontExistsF IfFontFeatureActiveTF fontspec addfontfeature addfontfeatures defaultfontfeatures fontfamily fontseries fontshape fontencoding fontsize selectfont usefont familydefault rmdefault sfdefault ttdefault bfdefault itdefault DeclareTextFontCommand
        rmfamily sffamily ttfamily bfseries mdseries itshape slshape scshape upshape normalfont tiny scriptsize footnotesize small normalsize large Large LARGE huge Huge
        alpha beta gamma delta epsilon varepsilon zeta eta theta vartheta iota kappa varkappa lambda mu nu xi pi varpi rho varrho sigma varsigma tau upsilon phi varphi chi psi omega digamma Gamma Delta Theta Lambda Xi Pi Sigma Upsilon Phi Psi Omega
        varGamma varDelta varTheta varLambda varXi varPi varSigma varUpsilon varPhi varPsi varOmega upalpha upbeta upgamma updelta upepsilon uptheta uplambda upmu upnu uppi uprho upsigma uptau upphi upchi uppsi upomega
        frac dfrac tfrac cfrac sfrac nicefrac genfrac binom dbinom tbinom sqrt root sum prod coprod int iint iiint iiiint idotsint oint oiint lim limsup liminf varlimsup varliminf injlim projlim max min sup inf arg argmax argmin det dim gcd hom ker deg log ln lg exp Pr sin cos tan cot sec csc sinh cosh tanh coth arcsin arccos arctan sen tg cotg cosec arcsen arctg senh tgh
        operatorname mathop mathbin mathrel mathopen mathclose mathpunct mathord mathinner mathstrut mathbf mathrm mathbb mathcal mathit mathsf mathtt mathfrak mathscr mathnormal boldsymbol bm pmb text intertext shortintertext textstyle displaystyle scriptstyle scriptscriptstyle limits nolimits displaylimits mathchoice mathpalette ensuremath
        left right middle big Big bigg Bigg bigl bigr bigm Bigl Bigr Bigm biggl biggr biggm Biggl Biggr Biggm lvert rvert lVert rVert vert Vert langle rangle lceil rceil lfloor rfloor lbrace rbrace lbrack rbrack lgroup rgroup lmoustache rmoustache ulcorner urcorner llcorner lrcorner backslash
        infty partial nabla hbar hslash ell wp Re Im aleph beth gimel daleth imath jmath emptyset varnothing angle measuredangle sphericalangle prime backprime top bot forall exists nexists neg lnot flat natural sharp clubsuit diamondsuit heartsuit spadesuit surd triangle Box Diamond square blacksquare lozenge blacklozenge bigstar complement eth mho Finv Game Bbbk checkmark maltese circledR circledS yen
        pm mp times div cdot ast star circ bullet cap cup uplus sqcap sqcup vee wedge land lor setminus smallsetminus wr diamond bigtriangleup bigtriangledown triangleleft triangleright lhd rhd unlhd unrhd oplus ominus otimes oslash odot bigcirc dagger ddagger amalg ltimes rtimes dotplus divideontimes boxplus boxminus boxtimes boxdot barwedge veebar curlyvee curlywedge intercal centerdot
        bigcap bigcup bigsqcup bigvee bigwedge bigodot bigotimes bigoplus biguplus leq le geq ge neq ne ll gg lll ggg equiv sim simeq asymp approx approxeq cong doteq propto models perp mid nmid parallel nparallel bowtie Join smile frown prec succ preceq succeq nleq ngeq nless ngtr leqslant geqslant eqslantless eqslantgtr lesssim gtrsim lessapprox gtrapprox lessgtr gtrless lneq gneq triangleq circeq bumpeq risingdotseq fallingdotseq backsim thicksim thickapprox coloneqq eqqcolon vcentcolon colon
        in ni notin owns subset supset subseteq supseteq nsubseteq nsupseteq subsetneq supsetneq sqsubset sqsupset sqsubseteq sqsupseteq Subset Supset vdash dashv vDash Vdash Vvdash nvdash nvDash therefore because
        to gets mapsto longmapsto leftarrow rightarrow leftrightarrow uparrow downarrow updownarrow Leftarrow Rightarrow Leftrightarrow Uparrow Downarrow Updownarrow longleftarrow longrightarrow longleftrightarrow Longleftarrow Longrightarrow Longleftrightarrow implies impliedby iff hookleftarrow hookrightarrow leftharpoonup leftharpoondown rightharpoonup rightharpoondown rightleftharpoons leftrightharpoons nearrow searrow swarrow nwarrow
        leadsto rightsquigarrow leftrightarrows rightleftarrows rightrightarrows leftleftarrows upuparrows downdownarrows twoheadrightarrow twoheadleftarrow nrightarrow nleftarrow nRightarrow nLeftarrow curvearrowright curvearrowleft circlearrowright circlearrowleft multimap xrightarrow xleftarrow xleftrightarrow xRightarrow xLeftarrow xmapsto
        hat widehat check widecheck tilde widetilde acute grave dot ddot dddot ddddot breve bar vec mathring overline underbar underbrace overbrace underbracket overbracket overrightarrow overleftarrow overleftrightarrow underrightarrow underleftarrow overset underset stackrel sideset substack prescript cancel bcancel xcancel cancelto boxed tag notag nonumber allowdisplaybreaks displaybreak
        cdots ldots vdots ddots dots dotsc dotsb dotsm dotsi dotso mathellipsis iddots quad qquad thinspace medspace thickspace negthinspace negmedspace negthickspace mspace mskip mkern thinmuskip medmuskip thickmuskip matrix pmatrix cases smash phantom hphantom vphantom mathllap mathrlap mathclap llap rlap clap adjustlimits splitfrac splitdfrac
        bmod pmod mod pod abs norm qty dd dv pdv fdv derivative ket bra braket ketbra expval comm vb va vu grad curl laplacian trace rank order eval
        num SI si qty unit ang numrange SIrange qtyrange numlist SIlist qtylist sisetup metre meter kilogram second ampere kelvin mole candela newton pascal joule watt coulomb volt ohm siemens farad tesla weber henry hertz lumen celsius degreeCelsius degree percent litre liter hour minute day tonne kilo mega giga tera milli micro nano pico centi deci hecto per squared cubed tothe raiseto square cubic
        ce cee chemfig chemname schemestart schemestop arrow tikz usetikzlibrary tikzset tikzstyle draw fill filldraw node path coordinate clip shade shadedraw foreach pgfplotsset addplot addlegendentry legend pgfmathsetmacro pgfmathparse pgfmathresult pgfplotstableread pgfplotstabletypeset pgfdeclarelayer pgfsetlayers pgfkeys matrix graph pic scoped
        ctikzset circuitikz fancyhf fancyhead fancyfoot fancyheadoffset lhead chead rhead lfoot cfoot rfoot pagestyle thispagestyle pagenumbering geometry newgeometry restoregeometry onehalfspacing doublespacing singlespacing setstretch linespread
        State Require Ensure Procedure EndProcedure Function EndFunction If ElsIf Else EndIf For ForAll EndFor While EndWhile Repeat Until Loop EndLoop Return Call Comment Statex Input Output KwIn KwOut KwData KwResult eIf uIf lIf ForEach SetKwInOut SetAlgoLined DontPrintSemicolon algorithmicrequire algorithmicensure algorithmiccomment
        def edef gdef xdef let global long outer relax expandafter noexpand csname endcsname string number romannumeral the jobname if ifx ifnum ifdim ifodd ifcase ifmmode iftrue iffalse ifdefined else fi or unless loop repeat begingroup endgroup bgroup egroup aftergroup advance multiply divide catcode char chardef mathchar mathchardef uppercase lowercase hfuzz vfuzz tolerance emergencystretch raggedbottom flushbottom sloppy fussy
        makeatletter makeatother AtBeginDocument AtEndDocument AtEndPreamble AtBeginEnvironment AtEndEnvironment BeforeBeginEnvironment AfterEndEnvironment RequirePackage PassOptionsToPackage PassOptionsToClass LoadClass ProvidesPackage ProvidesClass ProcessOptions CurrentOption DeclareOption NeedsTeXFormat usepackage ifthenelse equal isodd boolean newboolean setboolean toggletrue togglefalse newtoggle iftoggle ifdef ifstrequal ifstrempty apptocmd pretocmd patchcmd robustify ExplSyntaxOn ExplSyntaxOff
        typeout message errmessage show showthe PackageWarning ClassWarning everymath everydisplay everypar write immediate openout closeout special directlua pdfoutput pdfinfo pdfminorversion pdfcompresslevel pdftitle pdfsuppresswarningpagegroup pdfliteral
        lipsum blindtext Blindtext kant todo missingfigure listoftodos hl sethlcolor st ul so caps textsuperscript textsubscript enquote textquote blockquote epigraph lettrine ding dingfill faIcon href qrcode includestandalone includesvg svgpath graphicspath subimport import externaldocument tcbset newtcolorbox newtcbox tcbox tcblower newmdenv mdfsetup newtheoremstyle theoremstyle qedhere qedsymbol qed swapnumbers declaretheorem listoftheorems
        overfullrule underfull hyphenpenalty exhyphenpenalty widowpenalty clubpenalty brokenpenalty interlinepenalty predisplaypenalty postdisplaypenalty interfootnotelinepenalty samepage nopagebreak needspace afterpage par endgraf ignorespacesafterend obeylines obeyspaces frenchspacing nonfrenchspacing discretionary showhyphens
        IEEEauthorblockN IEEEauthorblockA IEEEkeywords IEEEpeerreviewmaketitle IEEEmembership IEEEPARstart IEEEoverridecommandlockouts keywords corauth cortext fntext ead tnotetext affiliation orcid ORCID email institution city country state postcode acmConference acmYear acmDOI setcopyright received ccsdesc shorttitle shortauthors
        CJKfamily Xeb zh pinyin textgreek textlatin textcyrillic cyrillictext greektext latintext ensureascii textasciimacron textopenbullet textreferencemark textnumero textcelsius textohm textohms texteurosign textwon textregistered texttrademark textservicemark textcopyleft textpilcrow textinterrobang textbardbl textbigcircle textcircled textsuperscript textonesuperior texttwosuperior textthreesuperior textordfeminine textordmasculine
        epigraphwidth dedication frontmatter mainmatter backmatter appendices addappheadtotoc appendixpage chapterstyle setsecnumdepth settocdepth maxtocdepth maxsecnumdepth cftsetindents cftchapfont cftsecfont cftdot cftdotsep cftsecleader cftchapleader tocloftpagestyle addtocontents contentsline numberline dottedtocline startcontents etocsettocstyle minitoc dominitoc
        """;

    /// <summary>Entornos de los paquetes corrientes, además de los que entiende el lector.</summary>
    private const string MoreEnvironments =
        """
        itemize enumerate description list trivlist document frame block alertblock exampleblock columns column beamercolorbox overlayarea overprint thebibliography appendices appendix letter tabbing picture lrbox theindex theorem lemma corollary proposition definition example remark teorema lema corolario proposicion definicion ejemplo observacion
        array matrix pmatrix bmatrix Bmatrix vmatrix Vmatrix smallmatrix cases dcases rcases aligned alignedat gathered split multlined CD tikzcd axis semilogxaxis semilogyaxis loglogaxis groupplot polaraxis tikzpicture scope circuitikz forest pgfonlayer
        algorithm algorithm2e algorithmic algorithmicx tcolorbox mdframed framed shaded leftbar otherlanguage tablenotes ltablex xltabular tblr longtblr NiceTabular NiceMatrix pNiceMatrix bNiceMatrix comment refsection refsegment IEEEkeywords IEEEbiography IEEEeqnarray highlights keyword CCSXML teaserfigure
        """;

    private const string TableEnvironments = "tabbing array matrix pmatrix bmatrix Bmatrix vmatrix Vmatrix smallmatrix cases dcases rcases aligned alignedat gathered split tikzcd xltabular tblr longtblr IEEEeqnarray CD";

    private const string MathEnvironments = "array matrix pmatrix bmatrix Bmatrix vmatrix Vmatrix smallmatrix cases dcases rcases aligned alignedat gathered split multlined CD tikzcd IEEEeqnarray IEEEeqnarray*";

    /// <summary>Los que tienen su propia forma de escribir: dentro solo se miran las llaves y los finales.</summary>
    private const string OwnLanguage = "axis semilogxaxis semilogyaxis loglogaxis groupplot polaraxis tikzpicture scope circuitikz forest pgfonlayer picture algorithm2e algorithm CCSXML";

    /// <summary>El paquete que define cada orden.</summary>
    private static readonly FrozenDictionary<string, string> PackageOf = Pairs(
        """
        graphicx: includegraphics resizebox scalebox rotatebox reflectbox graphicspath
        hyperref: href hypersetup autoref texorpdfstring phantomsection hypertarget hyperlink
        url: url
        amsmath: eqref dfrac tfrac text dbinom tbinom operatorname DeclareMathOperator intertext substack overset underset boxed iint iiint numberwithin xrightarrow xleftarrow
        amssymb: mathbb mathfrak leqslant geqslant nexists varnothing blacksquare therefore because lesssim gtrsim triangleq
        booktabs: toprule midrule bottomrule cmidrule addlinespace
        multirow: multirow
        xcolor: textcolor definecolor colorbox fcolorbox colorlet pagecolor
        biblatex: printbibliography addbibresource parencite textcite autocite footcite
        siunitx: SI si qty unit num ang sisetup DeclareSIUnit
        listings: lstset lstinputlisting lstinline lstdefinestyle
        minted: mintinline inputminted
        tikz: usetikzlibrary tikzset
        pgfplots: pgfplotsset
        cleveref: cref Cref
        caption: captionsetup captionof
        subcaption: subcaptionbox
        geometry: newgeometry
        setspace: onehalfspacing doublespacing setstretch
        fancyhdr: fancyhf fancyhead fancyfoot
        titlesec: titleformat titlespacing
        enumitem: setlist
        bm: bm
        cancel: cancel bcancel cancelto
        mhchem: ce
        pdfpages: includepdf
        csquotes: enquote
        lipsum: lipsum
        todonotes: todo
        ulem: sout uline uwave
        colortbl: cellcolor rowcolor
        """);

    private static readonly FrozenDictionary<string, string> PackageOfEnvironment = Pairs(
        """
        amsmath: align align* gather gather* multline multline* equation* flalign alignat aligned split cases pmatrix bmatrix vmatrix Bmatrix Vmatrix matrix subequations
        tikz: tikzpicture
        pgfplots: axis semilogxaxis semilogyaxis loglogaxis
        circuitikz: circuitikz
        listings: lstlisting
        minted: minted
        tabularx: tabularx
        longtable: longtable
        multicol: multicols
        wrapfig: wrapfigure wraptable
        subcaption: subfigure subtable
        amsthm: proof
        tcolorbox: tcolorbox
        algorithm: algorithm
        algpseudocode: algorithmic
        comment: comment
        pdflscape: landscape
        """);

    /// <summary>Los paquetes que se conocen y los que trae cada uno. Con uno que no está aquí no se puede decir que falte otro.</summary>
    private static readonly FrozenDictionary<string, string[]> Brings = Lists(
        """
        amsmath: amstext amsbsy amsopn
        mathtools: amsmath
        amssymb: amsfonts
        amsfonts: amsfonts
        empheq: mathtools amsmath
        physics: amsmath
        cases: amsmath
        witharrows: amsmath tikz
        unicode-math: amssymb fontspec
        newtxmath: amsmath amssymb
        newpxmath: amsmath amssymb
        stix: amssymb
        stix2: amssymb
        mathdesign: amssymb
        eulervm: amsfonts
        mathpazo: mathpazo
        graphicx: graphics
        graphics: graphics
        svg: graphicx
        overpic: graphicx
        epsfig: graphicx
        adjustbox: graphicx xcolor
        pdfpages: graphicx
        tikz: graphicx xcolor pgf
        pgf: graphicx xcolor
        pgfplots: tikz
        pgfplotstable: pgfplots
        circuitikz: tikz siunitx
        tikz-cd: tikz amsmath
        tikz-3dplot: tikz
        forest: tikz
        chemfig: tikz
        smartdiagram: tikz
        tcolorbox: tikz
        mdframed: xcolor
        todonotes: tikz
        hyperref: url
        bookmark: hyperref
        glossaries: glossaries
        glossaries-extra: glossaries
        biblatex: url
        biblatex-apa: biblatex
        apacite: url
        natbib: natbib
        cite: cite
        siunitx: amstext
        xcolor: color
        color: color
        colortbl: color
        nicematrix: amsmath tikz
        tabularray: tabularray
        subcaption: caption
        subfig: caption
        subfigure: subfigure
        caption: caption
        algorithm2e: algorithm
        algorithm: algorithm
        algorithmic: algpseudocode
        algorithmicx: algpseudocode
        algpseudocode: algorithmicx
        algcompatible: algpseudocode
        fvextra: fancyvrb
        minted: xcolor fancyvrb
        listingsutf8: listings
        mhchem: amsmath graphicx
        chemformula: amsmath tikz siunitx
        cleveref: cleveref
        ltablex: tabularx longtable
        xltabular: tabularx longtable
        threeparttablex: threeparttable longtable
        longtable: longtable
        lscape: pdflscape
        pdflscape: pdflscape
        multicol: multicol
        babel: babel
        """,
        "inputenc fontenc geometry fancyhdr setspace enumitem enumerate titlesec titling booktabs multirow makecell tabularx tabulary array longtable float placeins wrapfig rotating caption url bm cancel csquotes lipsum blindtext microtype parskip indentfirst "
        + "lmodern times mathptmx helvet courier palatino charter fourier kpfonts libertine cochineal ebgaramond newtxtext newpxtext tgtermes tgpagella textcomp textgreek fontspec polyglossia xeCJK CJKutf8 "
        + "appendix tocloft tocbibind minitoc etoc nomencl makeidx imakeidx acronym acro footmisc marginnote sidenotes lineno ulem soul verbatim fancyvrb listings comment import subfiles standalone docmute xr xr-hyper "
        + "amsthm ntheorem thmtools mathrsfs dsfont bbm esint gensymb eurosym steinmetz units nicefrac xfrac icomma mathabx wasysym marvosym pifont fontawesome fontawesome5 "
        + "lastpage afterpage flafter stfloats dblfloatfix balance flushend multicol pdflscape changepage ragged2e xspace calc ifthen etoolbox xparse xstring kvoptions pgffor datetime datetime2 isodate "
        + "threeparttable diagbox hhline arydshln dcolumn rotfloat sidecap framed shadow lettrine epigraph quotchap fncychap sectsty epstopdf qrcode algorithmicx keyval underscore anyfontsize relsize scrextend scrlayer-scrpage authblk orcidlink breakurl doi underscore upgreek textpos eso-pic background draftwatermark watermark hyphenat selinput cmap");

    /// <summary>Los paquetes que trae cada clase conocida.</summary>
    private static readonly FrozenDictionary<string, string[]> ClassBrings = Lists(
        """
        beamer: amsmath amssymb amsthm graphicx xcolor hyperref tikz
        amsart: amsmath amsthm amsfonts
        amsbook: amsmath amsthm amsfonts
        amsproc: amsmath amsthm amsfonts
        revtex4-2: natbib amsfonts url
        revtex4-1: natbib amsfonts url
        elsarticle: graphicx natbib
        memoir: booktabs setspace array tabularx
        standalone: graphicx
        """,
        "article report book letter proc minimal scrartcl scrreprt scrbook extarticle extreport extbook IEEEtran slides");

    private static readonly FrozenSet<string> Tabular = Set(TableEnvironments, LatexCommands.Tables.Keys, LatexCommands.Formulas.Keys);
    internal static readonly FrozenSet<string> Mathematical = Set(MathEnvironments, LatexCommands.Formulas.Keys);
    internal static readonly FrozenSet<string> Foreign = Set(OwnLanguage);
    private static readonly FrozenSet<string> Environments = Set(MoreEnvironments, LatexCommands.Transparent.Keys, LatexCommands.Floats, LatexCommands.Formulas.Keys, LatexCommands.Tables.Keys, LatexCommands.Verbatim);
    private static readonly FrozenSet<string> Commands = Set(
        MoreCommands, LatexCommands.Symbols.Keys, LatexCommands.Invisible.Keys, LatexCommands.EndParagraph, LatexCommands.Generated.Keys, LatexCommands.TextArguments, LatexCommands.Declarations, LatexCommands.BookHeadings, PackageOf.Keys);

    // ---- Lo que también sirve para completar mientras se escribe ----

    internal static IEnumerable<string> KnownCommands => Commands;

    internal static IEnumerable<string> KnownEnvironments => Environments;

    internal static IEnumerable<string> KnownPackages => Brings.Keys;

    internal static string? PackageFor(string command) => PackageOf.GetValueOrDefault(command);

    internal static string? PackageForEnvironment(string environment) => PackageOfEnvironment.GetValueOrDefault(environment);

    /// <summary>Los paquetes que carga un código, con los que traen; <c>null</c> si carga alguno que no se conoce o no tiene clase.</summary>
    internal static HashSet<string>? Loaded(string code)
    {
        var loaded = new HashSet<string>(StringComparer.Ordinal);
        var (hasClass, known) = (false, true);
        foreach (Match match in Loads().Matches(Comments().Replace(code, string.Empty)))
        {
            var isClass = match.Groups["what"].Value is "documentclass" or "LoadClass";
            hasClass |= isClass;
            foreach (var name in match.Groups["name"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                Add(name, isClass ? ClassBrings : Brings);
            }
        }

        return hasClass && known ? loaded : null;

        void Add(string name, FrozenDictionary<string, string[]> brings)
        {
            if (loaded.Add(name) && brings.TryGetValue(name, out var others))
            {
                foreach (var other in others)
                {
                    Add(other, Brings);
                }
            }
            else if (!brings.ContainsKey(name) && !Brings.Values.Any(b => b.Contains(name)))
            {
                known = false;
            }
        }
    }

    private static FrozenSet<string> Set(string words, params IEnumerable<string>[] more) =>
        more.SelectMany(m => m).Concat(words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToFrozenSet(StringComparer.Ordinal);

    private static IEnumerable<(string Key, string[] Values)> Rows(string rows) =>
        rows.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Split(':')).Select(r => (r[0].Trim(), r[1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

    private static FrozenDictionary<string, string> Pairs(string rows) =>
        Rows(rows).SelectMany(r => r.Values.Select(v => (Value: v, r.Key))).ToFrozenDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);

    private static FrozenDictionary<string, string[]> Lists(string rows, string alone)
    {
        var lists = Rows(rows).ToDictionary(r => r.Key, r => r.Values, StringComparer.Ordinal);
        foreach (var name in alone.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            lists.TryAdd(name, []);
        }

        return lists.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
