using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// La cinta de LaTeX: lo que escribe código. Con el cursor en las páginas, lo que tiene equivalente se aplica en ellas, así que
/// el mismo botón sirve en los dos lados.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly (string Package, string Use, string Icon)[] CommonPackages =
    [
        ("amsmath", "Ecuaciones", "\ue24a"), ("graphicx", "Imágenes", "\ue3f4"), ("booktabs", "Tablas con líneas de libro", "\uf191"), ("hyperref", "Vínculos", "\ue157"),
        ("siunitx", "Números con unidades", "\ue41c"), ("tikz", "Diagramas dibujados con código", "\ue97a"), ("float", "Figuras justo donde se ponen", "\uf1cd"), ("caption", "Leyendas de figuras y tablas", "\ue048"),
    ];

    private void BuildLatexControls()
    {
        CompileButton.Click += (_, _) =>
        {
            _codePending = true;
            AgeTexPdf(); // Pudo cambiar una imagen o una parte con otro programa.
            ReadCode();
            CheckCode();
            _code.FocusText();
        };
        AutoCompileButton.IsCheckedChanged += (_, _) =>
        {
            Settings.Compile = AutoCompileButton.IsChecked == true;
            FlushCode();
        };
        _code.Suggest = (text, at) => IsLatex && Settings.Complete ? LatexCompletion.At(text, at, Pages.Document) : null;
        LatexPdfButton.Click += (_, _) => Views.Mode = ViewMode.Preview;

        Both(TexBoldButton, "\\textbf{", "}", () => Pages.ToggleFormat(FormatToggle.Bold));
        Both(TexItalicButton, "\\textit{", "}", () => Pages.ToggleFormat(FormatToggle.Italic));
        Both(TexUnderlineButton, "\\underline{", "}", () => Pages.ToggleFormat(FormatToggle.Underline));
        Both(TexSuperscriptButton, "\\textsuperscript{", "}", () => Pages.ToggleFormat(FormatToggle.Superscript));
        Code(TexMonoButton, () => _code.Wrap("\\texttt{", "}"));
        Code(TexQuotesButton, () => _code.Wrap("``", "''"));
        Code(TexListButton, () => _code.InsertBlock("\\begin{itemize}\n  \\item |\n\\end{itemize}"));
        Code(TexNumbersButton, () => _code.InsertBlock("\\begin{enumerate}\n  \\item |\n\\end{enumerate}"));
        Code(TexCenterButton, () => _code.InsertBlock("\\begin{center}\n  |\n\\end{center}"));
        Code(TexCommentButton, _code.ToggleComment);
        Code(TexSectionButton, () => _code.InsertBlock("\\section{|}"));
        Code(TexSubsectionButton, () => _code.InsertBlock("\\subsection{|}"));
        Code(TexAbstractButton, () => _code.InsertBlock("\\begin{abstract}\n  |\n\\end{abstract}"));
        Code(TexEquationButton, () => _code.InsertBlock("\\begin{equation}\n  |\n\\end{equation}"));
        Code(TexFractionButton, () => _code.Wrap("\\frac{", "}{}"));
        Code(TexExponentButton, () => _code.Wrap("^{", "}"));
        Code(TexIntegralButton, () => _code.Wrap("\\int ", string.Empty));
        Code(TexSumButton, () => _code.Wrap("\\sum ", string.Empty));
        TexFormulasButton.Flyout = Gallery(menu => FormulaSample.Fill(menu,
            piece => _code.Wrap(piece.Split.Before, piece.Split.After),
            whole => _code.InsertBlock($"\\begin{{equation}}\n  {whole.Plain}|\n\\end{{equation}}")));
        Code(TexTidyButton, () => _code.Rewrite(Tidy(_code.Text)));
        TexFindButton.Click += (_, _) => OpenSearch(replace: false);
        TexReplaceButton.Click += (_, _) => OpenSearch(replace: true);

        Code(ArticleClassButton, () => SetClass("article"));
        Code(ThesisClassButton, () => SetClass("report"));
        Code(BeamerClassButton, () => SetClass("beamer"));
        Code(TwoColumnsButton, ToggleTwoColumns);
        PackagesButton.Flyout = Gallery(menu =>
        {
            menu.Title("Qué necesita el documento");
            menu.Rows(CommonPackages.Select(p => new Choice(p.Use, new TextBlock { Classes = { "icon" }, Text = p.Icon, FontSize = 24, Width = 30 }, () => AddPackage(p.Package))
            {
                Detail = UsesPackage(p.Package) ? $"{p.Package}, ya está puesto" : p.Package,
                Chosen = UsesPackage(p.Package),
                Enabled = !UsesPackage(p.Package),
            }));
        });

        void Code(Button button, Action action) => button.Click += (_, _) => action();
        void Both(Button button, string before, string after, Action onPages) => button.Click += (_, _) =>
        {
            if (_inCode || !OnScreen(Pages))
            {
                _code.Wrap(before, after);
            }
            else
            {
                Act(onPages);
            }
        };
    }

    private bool UsesPackage(string package) => Regex.IsMatch(_code.Text, @"\\usepackage(?:\[[^\]]*\])?\{[^}]*\b" + Regex.Escape(package) + @"\b[^}]*\}");

    /// <summary>Añade <c>\usepackage</c> tras los que ya hay o, si no hay ninguno, tras la clase.</summary>
    private void AddPackage(string package)
    {
        var text = _code.Text;
        var last = Packages().Matches(text).LastOrDefault() ?? DocumentClass().Match(text);
        if (last.Success)
        {
            var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            _code.Rewrite(text.Insert(last.Index + last.Length, $"{newLine}\\usepackage{{{package}}}"));
        }
        else
        {
            Status.Text = "Este archivo no tiene \\documentclass: los paquetes van en el archivo principal.";
        }
    }

    private void SetClass(string name)
    {
        var text = _code.Text;
        if (DocumentClass().Match(text) is { Success: true } match)
        {
            var group = match.Groups["class"];
            _code.Rewrite(text.Remove(group.Index, group.Length).Insert(group.Index, name));
        }
    }

    private void ToggleTwoColumns()
    {
        var text = _code.Text;
        if (DocumentClass().Match(text) is not { Success: true } match)
        {
            return;
        }

        var options = match.Groups["options"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!options.Remove("twocolumn"))
        {
            options.Add("twocolumn");
        }

        var line = $"\\documentclass{(options.Count > 0 ? $"[{string.Join(',', options)}]" : string.Empty)}{{{match.Groups["class"].Value}}}";
        _code.Rewrite(text.Remove(match.Index, match.Length).Insert(match.Index, line));
    }

    /// <summary>
    /// Sangra cada línea según los entornos que la contienen. No toca lo que se escribe tal cual (<c>verbatim</c>, listados), y
    /// el espacio al principio de una línea no cambia nada en LaTeX.
    /// </summary>
    internal static string Tidy(string code)
    {
        var newLine = code.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = code.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        var depth = 0;
        string? literal = null;
        for (var i = 0; i < lines.Length; i++)
        {
            if (literal is not null)
            {
                literal = lines[i].Contains($"\\end{{{literal}}}", StringComparison.Ordinal) ? null : literal;
                continue;
            }

            var line = lines[i].Trim();
            var environments = Environments().Matches(CommentStart().Replace(line, string.Empty)).Where(m => m.Groups[2].Value != "document").ToList();
            var opened = environments.FirstOrDefault(m => m.Groups[1].Value == "begin" && CodeOutline.Literal().IsMatch(m.Groups[2].Value))?.Groups[2].Value;
            var closes = environments.TakeWhile(m => m.Groups[1].Value == "end").Count();
            var indent = Math.Max(0, depth - closes);
            lines[i] = line.Length == 0 ? string.Empty : new string(' ', indent * 2) + line;
            if (opened is not null && !line.Contains($"\\end{{{opened}}}", StringComparison.Ordinal))
            {
                literal = opened;
                continue;
            }

            depth = Math.Max(0, depth + environments.Sum(m => m.Groups[1].Value == "begin" ? 1 : -1));
        }

        return string.Join(newLine, lines);
    }

    [GeneratedRegex(@"\\documentclass\s*(?:\[(?<options>[^\]]*)\])?\s*\{(?<class>[^}]*)\}")]
    private static partial Regex DocumentClass();

    [GeneratedRegex(@"^[ \t]*\\usepackage(?:\[[^\]]*\])?\{[^}]*\}", RegexOptions.Multiline)]
    private static partial Regex Packages();

    [GeneratedRegex(@"\\(begin|end)\{([^}]*)\}")]
    private static partial Regex Environments();

    [GeneratedRegex(@"(?<!\\)%.*$")]
    private static partial Regex CommentStart();
}
