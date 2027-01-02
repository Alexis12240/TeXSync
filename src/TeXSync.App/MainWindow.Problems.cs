using System.Collections.Concurrent;
using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using TeXSync.Formats.Latex;

namespace TeXSync.App;

/// <summary>El revisor de LaTeX en la ventana: subraya en el código, cuenta en la barra de estado y lista en su panel.</summary>
public sealed partial class MainWindow
{
    private readonly ProblemsPanel _problemsPanel = new() { Height = 240 };
    private readonly DispatcherTimer _checkTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    /// <summary>Lo que encontró en el código que se ve; vacío si no se ha revisado.</summary>
    private IReadOnlyList<LatexProblem> _problems = [];

    /// <summary>Las imágenes que el código ya cita y que se escribirán al guardar.</summary>
    private ImmutableArray<string> _newFigures = [];

    internal ProblemsPanel ProblemsList => _problemsPanel;

    private void BuildProblems()
    {
        _checkTimer.Tick += (_, _) => CheckCode();
        _code.TextShown += (_, _) => CheckSoon();
        foreach (var button in new[] { ProblemsButton, ReviewProblemsButton })
        {
            button.Click += (_, _) => ShowProblems(button.IsChecked == true);
        }

        ProblemsState.Click += (_, _) => ShowProblems(_code.Below is null);
        _problemsPanel.Closed += () => ShowProblems(false);
        _problemsPanel.Chosen += problem =>
        {
            _code.Select(problem.Start, problem.Length);
            if (LinkSidesButton.IsChecked == true && OnScreen(Pages) && BlockAt(problem.Start) is { } block)
            {
                Follow(() => Pages.ShowBlock(block));
            }
        };
        _problemsPanel.Fixed += FixProblem;
        _problemsPanel.FixedAll += () =>
        {
            var (code, count) = LatexCheck.FixAll(_code.Text, Pages.Document);
            _code.Rewrite(code);
            CheckCode();
            Status.Text = count == 1 ? "Un arreglo hecho. Ctrl+Z lo deshace." : $"{count} arreglos hechos. Ctrl+Z los deshace.";
        };
    }

    private void FixProblem(LatexProblem problem)
    {
        // Se habla del último código revisado: si ya cambió, se busca el mismo problema en el de ahora.
        var now = LatexCheck.Of(_code.Text, Pages.Document, Settings.CheckSuggestions, _newFigures).FirstOrDefault(p => p.Title == problem.Title && p.Reason == problem.Reason && Math.Abs(p.Line - problem.Line) < 3);
        if (now?.Fix is { } fix)
        {
            _code.Replace(fix.Start, fix.Length, fix.Text);
            _code.Reveal(fix.Start);
        }

        CheckCode();
    }

    internal void ShowProblems(bool shown)
    {
        if (shown && !OnScreen(_code))
        {
            Views.Mode = ViewMode.Split;
        }

        _code.Below = shown ? _problemsPanel : null;
        ProblemsButton.IsChecked = ReviewProblemsButton.IsChecked = shown;
    }

    private void CheckSoon()
    {
        _checkTimer.Stop();
        _checkTimer.Start();
    }

    /// <summary>Revisa el código que se ve, aparte para no frenar a quien escribe, y lo enseña si nadie lo cambió mientras.</summary>
    private async void CheckCode()
    {
        _checkTimer.Stop();
        var (text, document) = (_code.Text, Pages.Document);
        var latex = IsLatex && document is not null;
        var (suggestions, figures) = (Settings.CheckSuggestions, _newFigures);
        var problems = latex && Settings.Check ? await Task.Run(() => LatexCheck.Of(text, document, suggestions, figures)) : [];
        var declared = document?.Styles.DefaultParagraph.Language;
        var misspelt = latex && Settings.Spelling ? await Task.Run(() => Misspelt(text, declared)) : [];
        if (text != _code.Text)
        {
            CheckSoon();
            return;
        }

        // Lo de LaTeX solo vale para el código que compiló.
        _problems = latex && Settings.Check && Settings.CheckWithTex && _texSaid.Code == text
            ? [.. problems.Concat(FromTex(text, _texSaid.Issues, problems)).Where(p => suggestions || p.Severity != LatexSeverity.Suggestion).OrderBy(p => p.Severity).ThenBy(p => p.Start)]
            : problems;
        TexSoon();
        _misspelt = misspelt;
        _code.Problems =
        [
            .. _problems.Select(p => (p.Start, p.Length, p.Severity, p.Title)),
            .. misspelt.Select(m => (m.Start, m.Length, LatexSeverity.Suggestion, $"«{m.Word}» no está en el diccionario")),
        ];
        _problemsPanel.Show(_problems);
        ProblemsState.IsVisible = latex;
        if (!latex)
        {
            ShowProblems(false);
            return;
        }

        var worst = _problems.Count > 0 ? _problems[0].Severity : (LatexSeverity?)null;
        ProblemsIcon.Text = worst is { } severity ? ProblemsPanel.Glyph(severity) : Settings.Check ? "\ue86c" : "\ue8f5";
        ProblemsIcon[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(worst is { } color ? ProblemsPanel.Brush(color) : "SubBrush");
        ProblemsText.Text = _problems.Count > 0 ? ProblemsPanel.Count(_problems) : Settings.Check ? "Sin problemas" : "Sin revisar";
    }

    /// <summary>Una palabra del código que no está en el diccionario, como se lee y dónde está escrita.</summary>
    private sealed record Misspelling(int Start, int Length, string Word, string? Language);

    private IReadOnlyList<Misspelling> _misspelt = [];

    /// <summary>Las palabras de Omitir todas, mientras dure la ventana.</summary>
    private readonly ConcurrentDictionary<string, bool> _omitted = new(StringComparer.Ordinal);

    /// <summary>Lo ya revisado: al escribir solo cambia un párrafo.</summary>
    private Dictionary<(string Text, string? Language), (string? Language, (int Start, int Length)[] Words)> _spelled = [];

    /// <summary>Lo mal escrito de la prosa del código; cada párrafo en el idioma en que está, como en las páginas.</summary>
    private List<Misspelling> Misspelt(string code, string? declared)
    {
        var passages = LatexProse.Of(code);
        var spoken = Spelling.LanguageOf(string.Join('\n', passages.Take(20).Select(p => p.Text)), declared) ?? declared;
        var (known, now) = (_spelled, new Dictionary<(string Text, string? Language), (string? Language, (int Start, int Length)[] Words)>());
        var found = new List<Misspelling>();
        foreach (var passage in passages)
        {
            var key = (passage.Text, spoken);
            if (!now.TryGetValue(key, out var spelled))
            {
                if (!known.TryGetValue(key, out spelled))
                {
                    var language = Spelling.LanguageOf(passage.Text, spoken) ?? spoken;
                    spelled = (language, [.. Spelling.Find(passage.Text, language)]);
                }

                now[key] = spelled;
            }

            foreach (var (start, length) in spelled.Words)
            {
                var word = passage.Text.Substring(start, length);
                if (!_omitted.ContainsKey(word))
                {
                    var (at, size) = passage.InCode(start, length);
                    found.Add(new Misspelling(at, size, word, spelled.Language));
                }
            }
        }

        _spelled = now;
        return found;
    }

    /// <summary>Como en las páginas, el clic derecho sobre una palabra mal escrita pone arriba sus sugerencias.</summary>
    private void FillCodeSpelling(Gallery menu)
    {
        var (at, text) = (_code.Caret, _code.Text);
        if (_misspelt.FirstOrDefault(m => at >= m.Start && at <= m.Start + m.Length) is not { } wrong || _checkTimer.IsEnabled || wrong.Start + wrong.Length > text.Length)
        {
            return;
        }

        FillSuggestions(menu, wrong.Word, wrong.Language, suggestion => _code.Replace(wrong.Start, wrong.Length, LatexProse.Instead(text.Substring(wrong.Start, wrong.Length), suggestion)), () => _omitted[wrong.Word] = true);
    }
}
