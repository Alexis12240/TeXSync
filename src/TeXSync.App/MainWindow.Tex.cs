using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Threading;
using TeXSync.Distribution;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using TeXSync.Tex;

namespace TeXSync.App;

/// <summary>
/// El LaTeX del equipo en la ventana. Cuando el revisor no ve nada grave y se deja de escribir un momento, LaTeX pasa el
/// documento de verdad y lo que diga se suma a los problemas. El PDF que hace se ve al lado.
/// </summary>
public sealed partial class MainWindow
{
    private readonly TexCompiler _tex = TexCompiler.Create();
    private readonly DispatcherTimer _texTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private Action? _stopTex;

    /// <summary>Lo último que dijo LaTeX, y de qué código.</summary>
    private (string Code, ImmutableArray<TexIssue> Issues) _texSaid = (string.Empty, []);

    /// <summary>Con cuál LaTeX se compiló lo que se ve.</summary>
    private string? _texUsed;

    private void BuildTex()
    {
        _texTimer.Tick += (_, _) => TryTex();
        TexPdfButton.Click += (_, _) => ChooseSide(SideKind.TexPdf);
        _tex.Adding += ShowAdding;
        TexDrawings.Adding += ShowAdding;
        TexEngine.Changed += TexArrived;
        Closed += (_, _) =>
        {
            TexEngine.Changed -= TexArrived;
            TexDrawings.Adding -= ShowAdding;
            StopTex();
            _tex.Dispose();
        };

        void TexArrived() => Dispatcher.UIThread.Post(() =>
        {
            // Con otro LaTeX, lo que dijo el de antes ya no vale.
            var tex = DocumentTex?.Id;
            if (tex != _texUsed)
            {
                (_texUsed, _texSaid) = (tex, (string.Empty, []));
                if (_texPdfCode is not null)
                {
                    _texPdfCode = string.Empty;
                    if (_shownKind == SideKind.TexPdf)
                    {
                        TexPdfSoon();
                    }
                }
            }

            CheckSoon();
            RetryDrawings();
        });

        void ShowAdding(IReadOnlyList<string> names) => Dispatcher.UIThread.Post(() =>
        {
            if (names.Count > 0)
            {
                Status.Text = $"Agregando a LaTeX: {string.Join(", ", names)}. Solo pasa la primera vez.";
            }
            else
            {
                ShowStatus();
            }
        });
    }

    /// <summary>Lo que LaTeX dijo de este código, donde lo dijo. Si el revisor ya señala un error en esa línea, basta con el suyo, que trae arreglo.</summary>
    internal static IEnumerable<LatexProblem> FromTex(string code, IReadOnlyList<TexIssue> issues, IReadOnlyList<LatexProblem> known)
    {
        var starts = new List<int> { 0 };
        for (var at = code.IndexOf('\n', StringComparison.Ordinal); at >= 0; at = code.IndexOf('\n', at + 1))
        {
            starts.Add(at + 1);
        }

        foreach (var issue in issues)
        {
            var line = issue.File is null ? Math.Clamp(issue.Line, 1, starts.Count) : 1;
            if (issue.File is null && issue.Near is [not '\\', ..] && code.LastIndexOf(issue.Near, line < starts.Count ? starts[line] : code.Length - 1, StringComparison.Ordinal) is >= 0 and var asked)
            {
                // De un archivo que falta, LaTeX se queja donde deja de poder seguir, no donde se pidió.
                line = starts.FindLastIndex(s => s <= asked) + 1;
            }

            if (issue.IsError && known.Any(p => p.Severity == LatexSeverity.Error && p.Line == line))
            {
                continue;
            }

            var (start, end) = (starts[line - 1], line < starts.Count ? starts[line] - 1 : code.Length);
            var text = code[start..end];
            var near = issue.Near.Length > 0 ? text.LastIndexOf(issue.Near, StringComparison.Ordinal) : -1;
            var indent = text.Length - text.TrimStart().Length;
            (start, var length) = near >= 0 ? (start + near, issue.Near.Length) : (start + indent, Math.Max(text.Trim().Length, 0));
            yield return new(issue.IsError ? LatexSeverity.Error : LatexSeverity.Suggestion, start, length, line, issue.Title, issue.File is { } file ? $"{issue.Reason} Está en {file}, línea {issue.Line}." : issue.Reason, null);
        }
    }

    /// <summary>Lo que el revisor no puede ver sin compilar. Solo si no hay errores suyos: LaTeX diría lo mismo, y peor.</summary>
    private void TexSoon()
    {
        _texTimer.Stop();
        if (Settings.Check && Settings.CheckWithTex && !_problems.Any(p => p.Severity == LatexSeverity.Error) && _texSaid.Code != _code.Text && _code.Text.Contains(@"\begin{document}", StringComparison.Ordinal))
        {
            _texTimer.Start();
        }
    }

    private async void TryTex()
    {
        _texTimer.Stop();
        if (_shownKind == SideKind.TexPdf && OnScreen(SideHost))
        {
            MakeTexPdf();
            return;
        }

        if (!IsLatex || Pages.Document is not { } document)
        {
            return;
        }

        StopTex();
        var run = new CancellationTokenSource();
        Action stop = _stopTex = run.Cancel;
        var code = _code.Text;
        try
        {
            var (directory, tex) = (_file?.Home, DocumentTex);
            var result = await Task.Run(async () => await _tex.CheckAsync(JobOf(code, document, directory, tex), run.Token), run.Token);
            if (result is not null)
            {
                _texSaid = (code, result.Issues);
                CheckCode();
                if (!result.Added.IsEmpty)
                {
                    RetryDrawings();
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            // Se siguió escribiendo, o se cerró.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException)
        {
            // La revisión propia sigue; no se insiste con el mismo código.
            _texSaid = (code, []);
            Status.Text = SystemErrors.Tell(exception, "LaTeX no pudo revisar el documento");
        }
        finally
        {
            if (_stopTex == stop)
            {
                _stopTex = null;
            }

            run.Dispose();
        }
    }

    private void StopTex()
    {
        _stopTex?.Invoke();
        _stopTex = null;
    }

    private static TexJob JobOf(string code, Document document, string? directory, TexDistribution? tex) =>
        new(code, [.. LatexFile.Export(document, "figuras", DocumentFile.Painter).Figures.Select(f => (f.Path, f.Bytes))], directory, tex);

    /// <summary>El LaTeX que toca al documento abierto.</summary>
    private TexDistribution? DocumentTex => TexEngine.For(_file?.Path);

    // ---- El PDF de LaTeX, al lado ----

    /// <summary>El PDF que se ve al lado, y de qué código es.</summary>
    private PdfView? _texPdf;
    private string? _texPdfCode;
    private bool _makingTexPdf;

    private void CloseTexPdf()
    {
        if (_texPdf is { } pdf)
        {
            SideHost.Child = ReferenceEquals(SideHost.Child, pdf) ? null : SideHost.Child;
            pdf.Dispose();
        }

        (_texPdf, _texPdfCode) = (null, null);
    }

    /// <summary>El PDF se hace al abrir ese lado y, después, cuando se deja de escribir.</summary>
    private void TexPdfSoon()
    {
        if (_texPdfCode is null)
        {
            MakeTexPdf();
        }
        else if (_texPdfCode != _code.Text)
        {
            _texTimer.Stop();
            _texTimer.Start();
        }
    }

    /// <summary>Hace el PDF con LaTeX y lo pone al lado, por la página que se leía. Si no sale, se queda el de antes.</summary>
    private async void MakeTexPdf()
    {
        if (_makingTexPdf || Pages.Document is not { } document || !IsLatex)
        {
            return;
        }

        StopTex();
        _makingTexPdf = true;
        var (code, directory, tex) = (_code.Text, _file?.Home, DocumentTex);
        _texPdfCode = code;
        Status.Text = "LaTeX está haciendo el PDF…";
        try
        {
            var result = await Task.Run(() => _tex.CompileAsync(JobOf(code, document, directory, tex)));
            if (_texPdfCode != code)
            {
                return; // Mientras, se abrió otro documento.
            }

            _texSaid = (code, result.Issues);
            CheckCode();
            if (!result.Added.IsEmpty)
            {
                RetryDrawings();
            }

            if (result.Pdf is { } bytes)
            {
                ShowTexPdf(ReadPdf(bytes, readOnly: true));
            }

            var errors = result.Issues.Count(i => i.IsError);
            if (errors > 0)
            {
                ShowProblems(true);
            }

            Status.Text = (result.Pdf, errors) switch
            {
                (null, _) => "LaTeX no pudo hacer el PDF. Los motivos están en Problemas.",
                (_, 0) => "El PDF de al lado está al día.",
                _ => "El PDF salió, pero con errores. Están en Problemas.",
            };
            if (result.Pdf is null && _texPdf is null && _shownKind == SideKind.TexPdf)
            {
                SideHost.Child = Hint("LaTeX no pudo hacer el PDF. Los motivos están en Problemas; al corregirlos, aparece aquí.");
            }
        }
        catch (ObjectDisposedException)
        {
            // Se cerró la ventana.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException or InvalidDataException)
        {
            Status.Text = $"No se pudo hacer el PDF: {SystemErrors.Reason(exception)}";
        }
        finally
        {
            _makingTexPdf = false;
            if (_shownKind == SideKind.TexPdf && OnScreen(SideHost))
            {
                TexPdfSoon(); // Lo escrito mientras se hacía.
            }
        }
    }

    private void ShowTexPdf(PdfView pdf)
    {
        var (page, zoom) = _texPdf is { } old ? (old.ShownPage, old.Fits ? null : old.Zoom) : (1, (double?)null);
        _texPdf?.Dispose();
        _texPdf = pdf;
        if (_shownKind != SideKind.TexPdf)
        {
            return;
        }

        SideHost.Child = pdf;
        Dispatcher.UIThread.Post(() =>
        {
            pdf.Fit();
            if (zoom is { } kept)
            {
                pdf.Zoom = kept;
            }

            pdf.GoToPage(Math.Min(page, pdf.PageCount));
        }, DispatcherPriority.Loaded);
    }

    private async Task<bool> OfferTexAsync()
    {
        if (!TexEngine.CanInstall)
        {
            Status.Text = "Para esto hace falta LaTeX. Instala TeX Live y TeXSync lo encontrará.";
            return false;
        }

        var detail = $"TeXSync descarga uno pequeño ({TexEngine.DownloadSize / 1_000_000} MB) y agrega solo los paquetes que tus documentos necesiten. Mientras, puedes seguir escribiendo.";
        if (await Prompt.ChooseAsync(this, "Para hacer este PDF hace falta LaTeX", detail, [("Descargar", true)]) != true)
        {
            return false;
        }

        OpenSettings("LaTeX");
        return await SettingsView.InstallLatexAsync();
    }
}
