using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TeXSync.Distribution;
using TeXSync.Rendering;
using TeXSync.Tex;
using Border = Avalonia.Controls.Border;

namespace TeXSync.App;

/// <summary>
/// El PDF de LaTeX al lado, en vivo (ADR-0043). Mientras se escribe, pasadas rápidas, una detrás de otra y siempre con lo último;
/// al parar, el definitivo. Hasta que sale el primero se ve el que ya hubiera, y si algo falla se queda el último que salió bien.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Lo que se espera, como poco, entre uno y otro; si tardan, un cuarto de lo que tardan, para no ocupar todo el equipo.</summary>
    private const int LiveWait = 40;

    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(LiveWait) };
    private readonly Border _texPaper = new();
    private readonly TextBlock _texNoticeText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
    private Border _texNotice = null!;
    private Panel _texPane = null!;

    private PdfView? _texPdf;

    /// <summary>El código del último que se pidió; <c>null</c> si aún ninguno.</summary>
    private string? _texPdfCode;

    /// <summary>El último es definitivo, aunque sea para decir que no sale.</summary>
    private bool _texPdfSettled;

    /// <summary>El que se ve es de antes de abrir el documento.</summary>
    private bool _texPdfEarlier;

    /// <summary>Cambia al abrir otro documento: lo que llegue del anterior ya no vale.</summary>
    private int _texPdfTurn;

    private bool _makingTexPdf;
    private Stopwatch? _makingLive;
    private volatile bool _texAdding;

    private bool ShowsTexPdf => _shownKind == SideKind.TexPdf && IsLatex && OnScreen(SideHost);

    private void BuildTexPdf()
    {
        _texNotice = new Border
        {
            Classes = { "selectionBar" },
            Padding = new Thickness(12, 7),
            Margin = new Thickness(16, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            IsVisible = false,
            Child = _texNoticeText,
        };
        _texPane = new Panel { Children = { _texPaper, _texNotice } };
        _texPaper.Child = Hint("LaTeX está haciendo el PDF…");
        _liveTimer.Tick += (_, _) => MakeTexPdf(whole: false);
    }

    private void CloseTexPdf()
    {
        StopTex();
        _liveTimer.Stop();
        _texPaper.Child = Hint("LaTeX está haciendo el PDF…");
        _texPdf?.Dispose();
        _texPdfTurn++;
        (_texPdf, _texPdfCode, _texPdfSettled, _texPdfEarlier) = (null, null, false, false);
        TellTexPdf(null);
    }

    private void TellTexPdf(string? notice)
    {
        _texNoticeText.Text = notice;
        _texNotice.IsVisible = notice is not null;
    }

    /// <summary>Cambió algo que no es el código: otro LaTeX, una imagen.</summary>
    private void AgeTexPdf()
    {
        if (_texPdfCode is not null)
        {
            (_texPdfCode, _texPdfSettled) = (string.Empty, false);
            if (ShowsTexPdf)
            {
                TexPdfSoon();
            }
        }
    }

    /// <summary>El PDF se hace al abrir ese lado y, después, según se escribe.</summary>
    private void TexPdfSoon()
    {
        if (_texPdfCode is null)
        {
            ShowEarlierPdf();
            MakeTexPdf(whole: true);
        }
        else if (_texPdfCode != _code.Text)
        {
            // El definitivo puede esperar; no se corta si está agregando paquetes, ni una pasada rápida, que acaba enseguida.
            if (!_texAdding && (_makingLive is null || _makingLive.Elapsed > TimeSpan.FromSeconds(4)))
            {
                StopTex();
            }

            _texTimer.Stop();
            if (!_liveTimer.IsEnabled)
            {
                _liveTimer.Start(); // No vuelve a contar con cada letra: escribiendo seguido no saldría ninguno.
            }
        }
        else if (!_texPdfSettled && !_makingTexPdf && !_texTimer.IsEnabled)
        {
            _texTimer.Start();
        }
    }

    /// <summary>Hace el PDF y lo pone al lado, por donde se leía.</summary>
    /// <param name="whole">El definitivo; si no, uno rápido, que puede llevar algún número de antes.</param>
    private async void MakeTexPdf(bool whole)
    {
        _liveTimer.Stop();
        if (_makingTexPdf || Pages.Document is not { } document || !IsLatex)
        {
            return; // Al acabar el de ahora se mira si hace falta otro.
        }

        StopTex();
        _makingTexPdf = true;
        var run = new CancellationTokenSource();
        Action stop = _stopTex = run.Cancel;
        var (turn, code, directory, tex) = (_texPdfTurn, _code.Text, _file?.Home, DocumentTex);
        (_texPdfCode, _texPdfSettled, _makingLive) = (code, false, whole ? null : Stopwatch.StartNew());
        if (whole && (_texPdf is null || _texPdfEarlier))
        {
            Status.Text = "LaTeX está haciendo el PDF…";
        }

        try
        {
            var result = await Task.Run(() =>
            {
                var job = JobOf(code, document, directory, tex);
                return whole ? _tex.CompileAsync(job, early => Dispatcher.UIThread.Post(() => ShowFirst(early)), run.Token) : _tex.GlanceAsync(job, run.Token);
            });
            if (turn != _texPdfTurn)
            {
                return; // Mientras, se abrió otro documento.
            }

            var errors = result.Issues.Count(i => i.IsError);
            if (!whole && (errors > 0 || result.Pdf is null))
            {
                return; // Está a medio escribir: se queda el de antes, y al parar se dirá.
            }

            if (result.Pdf is { } bytes)
            {
                await ShowTexPdfAsync(bytes, turn);
                if (turn != _texPdfTurn)
                {
                    return;
                }
            }

            if (_texPdfCode != code || !(whole || result.Settled))
            {
                return;
            }

            _texPdfSettled = true;
            _texSaid = (code, result.Issues);
            CheckCode();
            if (!result.Added.IsEmpty)
            {
                RetryDrawings();
            }

            if (errors > 0)
            {
                ShowProblems(true);
            }
            else if (result.Pdf is { } made && _file?.Path is { } path)
            {
                _ = Task.Run(() => KeptPdfs.Keep(path, made), CancellationToken.None);
            }

            TellTexPdf(result.Pdf is null && _texPdf is not null ? "El de ahora no salió: este es el último que se pudo hacer. Los motivos están en Problemas." : null);
            Status.Text = (result.Pdf, errors) switch
            {
                (null, _) => "LaTeX no pudo hacer el PDF. Los motivos están en Problemas.",
                (_, 0) => "El PDF de al lado está al día.",
                _ => "El PDF salió, pero con errores. Están en Problemas.",
            };
            if (_texPdf is null)
            {
                _texPaper.Child = Hint("LaTeX no pudo hacer el PDF. Los motivos están en Problemas; al corregirlos, aparece aquí.");
            }
        }
        catch (Exception exception) when (exception is ObjectDisposedException or OperationCanceledException)
        {
            // Se cerró la ventana, o se siguió escribiendo.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException or InvalidDataException)
        {
            if (turn == _texPdfTurn)
            {
                _texPdfSettled = _texPdfCode == code; // Con el mismo código no se insiste.
                Status.Text = $"No se pudo hacer el PDF: {SystemErrors.Reason(exception)}";
                if (_texPdf is null)
                {
                    _texPaper.Child = Hint("No se pudo hacer el PDF. El motivo está abajo.");
                }
            }
        }
        finally
        {
            if (_makingLive is { } watch)
            {
                _liveTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(watch.ElapsedMilliseconds / 4, LiveWait, 2000));
            }

            (_makingTexPdf, _makingLive) = (false, null);
            if (_stopTex == stop)
            {
                _stopTex = null;
            }

            run.Dispose();
            if (ShowsTexPdf)
            {
                if (whole && turn == _texPdfTurn && _texPdfCode == code && _code.Text == code && !_texPdfSettled)
                {
                    _texTimer.Start();
                }
                else
                {
                    TexPdfSoon(); // Lo escrito mientras se hacía, o el definitivo.
                }
            }
        }

        // El de la primera pasada, si no hay otro mejor a la vista.
        async void ShowFirst(byte[] early)
        {
            if (turn == _texPdfTurn && _texPdf is null && !_texPdfSettled)
            {
                await ShowTexPdfAsync(early, turn);
                if (turn == _texPdfTurn && !_texPdfSettled)
                {
                    TellTexPdf("Faltan el índice y las referencias: ya vienen.");
                }
            }
        }
    }

    /// <summary>Mientras sale el primero, el PDF que ya hay en su carpeta o el último que hizo TeXSync; el más nuevo de los dos.</summary>
    private async void ShowEarlierPdf()
    {
        if (_file is not { } file)
        {
            return;
        }

        var (turn, edited) = (_texPdfTurn, Edited);
        var found = await Task.Run(() => KeptPdfs.Latest(file.Path, file.DocumentPath));
        if (found is not { } earlier || turn != _texPdfTurn || _texPdf is not null)
        {
            return;
        }

        _texPdfEarlier = true;
        await ShowTexPdfAsync(earlier.Bytes, turn, earlier: true);
        if (turn == _texPdfTurn && _texPdfEarlier && _texPdf is not null)
        {
            TellTexPdf((earlier.IsOwn ? "Este es el último que hizo TeXSync" : $"Este es el {earlier.Name} de tu carpeta")
                + (edited || earlier.IsOld ? ", de antes de los últimos cambios. " : ". ") + "El de ahora ya viene.");
        }
    }

    /// <summary>Lo pone en lugar del que se ve, sin moverse de donde se leía.</summary>
    private async Task ShowTexPdfAsync(byte[] bytes, int turn, bool earlier = false)
    {
        if (_texPdf is { } shown)
        {
            if (earlier)
            {
                return; // Ya llegó uno de ahora.
            }

            if (!await shown.RenewAsync(bytes) && turn == _texPdfTurn)
            {
                throw new InvalidDataException("El PDF que hizo LaTeX no se puede leer.") { Source = "TeXSync" };
            }
        }
        else
        {
            var pdf = await Task.Run(() => PdfView.CanOpen(bytes)) && turn == _texPdfTurn ? ReadPdf(bytes, readOnly: true) : null;
            if (pdf is null)
            {
                return;
            }

            if (_texPdf is not null)
            {
                pdf.Dispose(); // Llegaron dos a la vez, el de antes y el de ahora.
                await ShowTexPdfAsync(bytes, turn, earlier);
                return;
            }

            _texPdf = pdf;
            _texPaper.Child = pdf;
            Dispatcher.UIThread.Post(pdf.Fit, DispatcherPriority.Loaded);
        }

        if (!earlier && turn == _texPdfTurn)
        {
            _texPdfEarlier = false;
            TellTexPdf(null);
        }
    }

    /// <summary>Abre en su propia ventana el PDF de al lado; si aún no es el definitivo, lo termina antes.</summary>
    private async void OpenTexPdfApart()
    {
        if (_texPdf is not { } shown || Pages.Document is not { } document)
        {
            return;
        }

        try
        {
            var (code, directory, tex) = (_code.Text, _file?.Home, DocumentTex);
            var bytes = _texPdfSettled && _texPdfCode == code ? null
                : (await Task.Run(() => _tex.CompileAsync(JobOf(code, document, directory, tex)))).Pdf;
            OpenWindow().ShowPdf(ReadPdf(bytes ?? shown.Save()), null, Path.GetFileNameWithoutExtension(_name) + ".pdf");
        }
        catch (ObjectDisposedException)
        {
            // Se cerró la ventana.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or TimeoutException or InvalidDataException)
        {
            Status.Text = $"No se pudo abrir el PDF: {SystemErrors.Reason(exception)}";
        }
    }
}
