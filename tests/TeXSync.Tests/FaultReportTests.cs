using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using Xunit;

namespace TeXSync.Tests;

/// <summary>Los reportes de fallos: lo que llevan, lo que nunca llevan y cuándo salen.</summary>
[Collection(Alone)]
public sealed class FaultReportTests
{
    /// <summary>El buzón es uno para toda la app: a la vez, otra prueba podría dejar aquí un reporte suyo.</summary>
    private const string Alone = "Reportes de fallos";

    private const string Secret = @"C:\Users\María Pérez\Tesis secreta\capítulo 1.docx";

    [Fact]
    public void A_report_never_carries_the_message_the_paths_or_the_data_of_the_fault()
    {
        var report = FaultReport.Of(Fail(), "Word", closed: false);

        var sent = JsonSerializer.Serialize(report, ReportJson.Default.FaultReport);
        foreach (var secret in new[] { "María", "Mar\\u00EDa", "rez", "secret", "Tesis", "docx", "Users", ":\\\\", "/home", "/src/", ".cs", Environment.UserName, Environment.MachineName })
        {
            Assert.DoesNotContain(secret, sent, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(["System.InvalidOperationException", "System.IO.FileNotFoundException"], report.Errors);
        Assert.Contains(report.Calls, c => c.Contains("FaultReportTests", StringComparison.Ordinal));
    }

    [Fact]
    public void What_is_sent_is_a_closed_list_and_all_of_it_can_be_seen_before()
    {
        var report = FaultReport.Of(Fail(), "Word", closed: true);
        using var sent = JsonDocument.Parse(JsonSerializer.Serialize(report, ReportJson.Default.FaultReport));

        // Si se añade un dato, que sea a propósito: aquí, en el buzón y en lo que se enseña.
        Assert.Equal(["id", "version", "system", "format", "errors", "code", "calls", "closed", "text"], sent.RootElement.EnumerateObject().Select(p => p.Name));
        var told = report.Tell();
        foreach (var value in sent.RootElement.EnumerateObject().SelectMany(p => p.Value.ValueKind == JsonValueKind.Array ? p.Value.EnumerateArray().Select(v => v.GetString()!) : p.Value.ValueKind == JsonValueKind.String ? [p.Value.GetString()!] : []))
        {
            Assert.Contains(value, told, StringComparison.Ordinal);
        }

        Assert.Contains("se cerró", told, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"Se cierra con C:\Users\ana\Mi tesis final.docx al abrir", "Se cierra con [ruta] al abrir")]
    [InlineData(@"Está en \\servidor\comun\notas.tex", "Está en [ruta]")]
    [InlineData("Abrí /home/ana/tesis.tex y falló", "Abrí [ruta] y falló")]
    [InlineData(@"Abro C:\Users\ana\Mi tesis.docx y falla con el zoom al 1.5 en la preliminar.16", "Abro [ruta] y falla con el zoom al 1.5 en la preliminar.16")]
    [InlineData(@"C:\Users\ana\Mi tesis.docx. Luego se cierra al imprimir y/o exportar", "[ruta]. Luego se cierra al imprimir y/o exportar")]
    [InlineData(@"De C:\Ana López\a.docx a D:\Mis cosas\b.pdf pierde tablas", "De [ruta] a [ruta] pierde tablas")]
    [InlineData(@"En ""C:\Users\Ana López"" no guarda", @"En ""[ruta]"" no guarda")]
    [InlineData(@"En «C:\Users\Ana López» no guarda", "En «[ruta]» no guarda")]
    // Lo que sigue puede ser parte de la ruta: se borra de más.
    [InlineData(@"En C:\Users\Ana López no guarda", "En [ruta]")]
    [InlineData(@"En C:\Users\ana.lopez pérez\Mi tesis.docx falla", "En [ruta] falla")]
    [InlineData(@"En C:\notas.tex de Ana\Carta a Luis falla", "En [ruta]")]
    [InlineData(@"En C:\Carta.docx de Ana López.docx falla", "En [ruta] falla")]
    [InlineData(@"En C:\Carta.docx de Ana.copia falla", "En [ruta]")]
    [InlineData(@"En C:\Carta.docx.ana lopez falla", "En [ruta]")]
    [InlineData("Escríbeme a ana.lopez@correo.mx", "Escríbeme a [correo]")]
    [InlineData("Soy Analu, equipo PC-DE-ANA", "Soy [nombre], equipo [nombre]")]
    [InlineData("Falla 1/2 y también y/o en las tablas", "Falla 1/2 y también y/o en las tablas")]
    public void What_a_person_writes_goes_without_paths_mails_or_names(string written, string expected) =>
        Assert.Equal(expected, FaultReport.Clean(written, "analu", "pc-de-ana"));

    [Fact]
    public void The_same_fault_has_the_same_id_and_another_has_another()
    {
        Assert.Equal(FaultReport.Of(Fail(), "Word", false).Id, FaultReport.Of(Fail(), "PDF", true).Id);
        Assert.NotEqual(FaultReport.Of(Fail(), "Word", false).Id, FaultReport.Of(FailOtherwise(), "Word", false).Id);
        Assert.Matches("^[0-9a-f]{12}$", FaultReport.Of(new InvalidOperationException(), "Word", false).Id);
    }

    [Fact]
    public void Nothing_leaves_until_the_person_says_yes_and_then_each_fault_once() => WithMailbox(async box =>
    {
        Assert.False(FaultReports.Add(Fail(), "Word", closed: false));
        await FaultReports.SendAsync();
        Assert.Empty(box.Received);
        Assert.True(FaultReports.MustAsk);

        FaultReports.Answer(ReportChoice.Always);
        await FaultReports.SendAsync();
        Assert.Single(box.Received);
        Assert.False(FaultReports.MustAsk);

        FaultReports.Forget(); // Como al volver a abrir TeXSync.
        Assert.False(FaultReports.Add(Fail(), "Word", closed: false));
        await FaultReports.SendAsync();
        Assert.Single(box.Received);

        Assert.True(FaultReports.Add(FailOtherwise(), "Word", closed: true));
        Assert.Single(box.Received); // Se está cerrando: espera al siguiente arranque.
        await FaultReports.SendAsync();
        Assert.Equal(2, box.Received.Count);
    });

    [Fact]
    public void Not_now_asks_again_only_for_another_fault_and_yes_still_sends_all() => WithMailbox(async box =>
    {
        FaultReports.Add(Fail(), "Word", closed: true);
        Assert.True(FaultReports.MustAsk);
        FaultReports.Postpone();

        FaultReports.Forget(); // Como al volver a abrir TeXSync.
        Assert.False(FaultReports.MustAsk);
        FaultReports.Add(Fail(), "PDF", closed: false);
        Assert.False(FaultReports.MustAsk);
        FaultReports.Add(FailOtherwise(), "Word", closed: false);
        Assert.True(FaultReports.MustAsk);

        FaultReports.Answer(ReportChoice.Always);
        await FaultReports.SendAsync();
        Assert.Equal(2, box.Received.Count);
    });

    [Fact]
    public void A_damaged_file_that_is_rejected_does_not_open_the_question() => WithMailbox(_ =>
    {
        var file = Path.Combine(FaultReports.Folder, "dañado.docx");
        File.WriteAllBytes(file, Packages.Save(DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [new Paragraph(null, [new TextRun("Hola.")])] }));
        using (var package = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            package.GetEntry("word/document.xml")!.Delete();
            using var part = new StreamWriter(package.CreateEntry("word/document.xml").Open());
            part.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p>");
        }

        Headless.Run(() =>
        {
            var window = new MainWindow();
            Assert.Null(window.OpenFile(file));

            Assert.False(FaultReports.MustAsk);
            Assert.Contains("dañado", window.FindControl<TextBlock>("Status")!.Text, StringComparison.Ordinal);
            window.CloseWithoutAsking();
        });
        Assert.Contains("Exception", File.ReadAllText(Path.Combine(FaultReports.Folder, "reportes.json")), StringComparison.Ordinal); // Con el sí, saldría.
        return Task.CompletedTask;
    });

    [Fact]
    public void Saying_no_forgets_what_waited_and_keeps_nothing_more() => WithMailbox(async box =>
    {
        FaultReports.Add(Fail(), "Word", closed: false);
        FaultReports.Answer(ReportChoice.Never);
        FaultReports.Add(FailOtherwise(), "Word", closed: false);

        Assert.Null(FaultReports.Next);
        Settings.Reports = ReportChoice.Always;
        await FaultReports.SendAsync();
        Assert.Empty(box.Received);
    });

    [Fact]
    public void Without_a_mailbox_nothing_is_kept() => WithMailbox(_ =>
    {
        FaultReports.Mailbox = null;
        Assert.False(FaultReports.Add(Fail(), "Word", closed: false));
        Assert.Null(FaultReports.Next);
        Assert.False(FaultReports.MustAsk);
        return Task.CompletedTask;
    });

    [Fact]
    public void If_the_mailbox_is_down_it_waits_and_if_it_rejects_it_does_not_insist() => WithMailbox(async box =>
    {
        Settings.Reports = ReportChoice.Always;
        box.Answer = HttpStatusCode.BadGateway;
        Assert.False(await FaultReports.SendAsync(FaultReport.Written("La tabla sale encimada", "Word")));
        box.Answer = HttpStatusCode.BadRequest;
        await FaultReports.SendAsync();
        await FaultReports.SendAsync();
        Assert.Equal(2, box.Received.Count);
    });

    [Fact]
    public void What_a_person_writes_is_sent_even_if_faults_are_not() => WithMailbox(async box =>
    {
        Settings.Reports = ReportChoice.Never;
        Assert.True(await FaultReports.SendAsync(FaultReport.Written("La tabla sale encimada", "Word")));
        Assert.Contains("La tabla sale encimada", JsonDocument.Parse(Assert.Single(box.Received)).RootElement.GetProperty("text").GetString(), StringComparison.Ordinal);
    });

    [Fact]
    public void The_window_shows_all_that_is_sent_and_asks_for_some_words() => Headless.Run(() =>
    {
        var dialog = new ReportDialog("LaTeX");
        dialog.Show();
        var (box, sent, send) = (Find<TextBox>("WrittenBox"), Find<SelectableTextBlock>("Sent"), Find<Button>("OkButton"));
        Assert.False(send.IsEnabled);

        box.Text = $"No abre {Secret}";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(); // TextChanged llega después.

        Assert.True(send.IsEnabled);
        Assert.StartsWith("No abre [ruta]\n", sent.Text, StringComparison.Ordinal);
        Assert.Contains("Documento: LaTeX", sent.Text, StringComparison.Ordinal);
        dialog.Close();

        T Find<T>(string name) where T : Control => dialog.GetVisualDescendants().OfType<T>().First(c => c.Name == name);
    });

    [Fact]
    public void After_a_fault_the_window_offers_to_see_the_report_and_never_says_the_name_of_the_document() => WithMailbox(_ =>
    {
        Headless.Run(() =>
        {
            var window = new MainWindow();
            window.Show(DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [new Paragraph(null, [new TextRun("Hola.")])] }, null, "Tesis secreta.docx");
            Assert.Equal("Word", window.FormatInReports);
            FaultReports.Add(Fail(), window.FormatInReports, closed: false);

            window.SayFault(told: false);

            var button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "BannerButton") ?? window.FindControl<Button>("BannerButton")!;
            Assert.Equal("Ver el reporte", button.Content);
            Assert.DoesNotContain("secreta", FaultReports.Next!.Tell(), StringComparison.OrdinalIgnoreCase);
            window.CloseWithoutAsking();
        });
        return Task.CompletedTask;
    });

    private static InvalidOperationException Fail()
    {
        try
        {
            try
            {
                throw new FileNotFoundException($"No se encontró {Secret}", Secret);
            }
            catch (FileNotFoundException exception)
            {
                throw new InvalidOperationException($"Falló con {Secret}", exception) { Data = { ["ruta"] = Secret }, HelpLink = Secret, Source = Secret };
            }
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }
    }

    private static FormatException FailOtherwise()
    {
        try
        {
            throw new FormatException(Secret);
        }
        catch (FormatException exception)
        {
            return exception;
        }
    }

    /// <summary>Con un buzón de mentira y nada guardado; al acabar, todo como estaba.</summary>
    private static void WithMailbox(Func<Mailbox, Task> test)
    {
        lock (Turn)
        {
            Headless.Start();
            var before = FaultReports.Folder;
            using var box = new Mailbox();
            try
            {
                FaultReports.Folder = Directory.CreateTempSubdirectory("texsync-reportes-").FullName;
                FaultReports.Forget();
                FaultReports.Mailbox = box.Address;
                Settings.Reports = ReportChoice.Ask;
                test(box).GetAwaiter().GetResult();
            }
            finally
            {
                FaultReports.Mailbox = null;
                Settings.Reports = ReportChoice.Ask;
                Directory.Delete(FaultReports.Folder, true);
                FaultReports.Folder = before;
                FaultReports.Forget();
            }
        }
    }

    private static readonly Lock Turn = new();

    private sealed class Mailbox : IDisposable
    {
        private readonly HttpListener _listener = new();

        public Mailbox()
        {
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Address = new($"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/");
            }

            _listener.Prefixes.Add(Address.AbsoluteUri);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    var context = await _listener.GetContextAsync();
                    using var reader = new StreamReader(context.Request.InputStream);
                    Received.Add(await reader.ReadToEndAsync());
                    context.Response.StatusCode = (int)Answer;
                    context.Response.Close();
                }
            });
        }

        public Uri Address { get; }

        public List<string> Received { get; } = [];

        public HttpStatusCode Answer { get; set; } = HttpStatusCode.Accepted;

        public void Dispose() => _listener.Close();
    }

    [CollectionDefinition(Alone, DisableParallelization = true)]
    public sealed class AloneInTurn;
}
