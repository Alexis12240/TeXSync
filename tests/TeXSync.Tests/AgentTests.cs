using System.Text;
using System.Text.Json.Nodes;
using TeXSync.Agent;
using Xunit;

namespace TeXSync.Tests;

/// <summary>Lo que puede hacer un agente de IA: leer, revisar y proponer. El documento solo lo cambia la persona.</summary>
public sealed class AgentTests : IDisposable
{
    private const string Report = "\\documentclass{article}\n\\begin{document}\n\\section{Uno}\nPérez & Ruiz\n\\section{Dos}\n\\includegraphics[width=9cm]{a}\n% \\includegraphics[width=9cm]{b}\n\\begin{verbatim}\n\\includegraphics[width=9cm]{c}\n\\end{verbatim}\n\\end{document}\n";

    private readonly string _root = Directory.CreateTempSubdirectory("texsync-agente").FullName;
    private readonly string _folder;
    private readonly string _path;

    public AgentTests()
    {
        Environment.SetEnvironmentVariable("TEXSYNC_PROPUESTAS", Path.Combine(_root, "propuestas"));
        _folder = Directory.CreateDirectory(Path.Combine(_root, "documento")).FullName;
        _path = Path.Combine(_folder, "informe.tex");
        File.WriteAllText(_path, Report);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("TEXSYNC_PROPUESTAS", null);
        Directory.Delete(_root, recursive: true);
    }

    private string Run(string action, string input = "{}") => new Toolbox(_folder).Run(action, JsonNode.Parse(input)!.AsObject());

    private string Accept()
    {
        var draft = Draft.Open(_path);
        draft.Accept(draft.Proposals.Select(p => p.Number).ToHashSet());
        return File.ReadAllText(_path);
    }

    [Fact]
    public void A_proposal_waits_for_the_person_and_changes_only_what_it_says()
    {
        Run("proponer", """{"motivo":"El signo","cambios":[{"buscar":"Pérez & Ruiz","poner":"Pérez \\& Ruiz"}]}""");
        Assert.Equal(Report, File.ReadAllText(_path));
        Assert.Contains("Pendiente", Run("ver"), StringComparison.Ordinal);
        Assert.Equal(Report.Replace("z & R", "z \\& R", StringComparison.Ordinal), Accept());
    }

    [Fact]
    public void A_rule_leaves_comments_and_literal_code_alone()
    {
        Run("proponer", """{"motivo":"Ancho","cambios":[{"regla":"width=\\d+cm","poner":"width=\\textwidth"}]}""");
        Assert.Equal(Report.Replace("width=9cm]{a}", "width=\\textwidth]{a}", StringComparison.Ordinal), Accept());
    }

    [Fact]
    public void Line_endings_and_encoding_stay_as_they_were()
    {
        var old = Encoding.Latin1.GetBytes(Report.ReplaceLineEndings("\r\n"));
        File.WriteAllBytes(_path, old);
        Run("proponer", """{"motivo":"El signo","cambios":[{"buscar":"\\section{Uno}\nPérez & Ruiz","poner":"\\section{Uno}\nPérez \\& Ruiz"}]}""");
        Accept();
        Assert.Equal(Encoding.Latin1.GetBytes(Report.ReplaceLineEndings("\r\n").Replace("z & R", "z \\& R", StringComparison.Ordinal)), File.ReadAllBytes(_path));
    }

    [Fact]
    public void A_proposal_follows_the_text_when_the_person_edits_and_is_dropped_when_it_no_longer_fits()
    {
        Run("proponer", """{"motivo":"El signo","cambios":[{"buscar":"& Ruiz","poner":"\\& Ruiz"}]}""");
        Run("proponer", """{"motivo":"Ancho","cambios":[{"buscar":"width=9cm","linea":6,"poner":"width=8cm"}]}""");
        var edited = Report.Replace("\\begin{document}\n", "\\begin{document}\nAlgo nuevo.\n", StringComparison.Ordinal).Replace("9cm]{a}", "7cm]{a}", StringComparison.Ordinal);
        File.WriteAllText(_path, edited);
        Assert.Contains("ya no encaja", Run("ver"), StringComparison.Ordinal);
        Assert.Equal(edited.Replace("z & R", "z \\& R", StringComparison.Ordinal), Accept());
    }

    [Theory]
    [InlineData("""{"archivo":"../secreto.tex","desde":1}""", "fuera de la carpeta")]
    [InlineData("""{"archivo":"/etc/passwd","desde":1}""", "fuera de la carpeta")]
    [InlineData("""{"archivo":"enlace.tex","desde":1}""", "fuera de la carpeta")]
    [InlineData("""{"archivo":"claves.txt","desde":1}""", "Solo se pueden abrir")]
    public void An_agent_does_not_leave_the_folder(string input, string says)
    {
        File.WriteAllText(Path.Combine(_root, "secreto.tex"), "secreto");
        File.WriteAllText(Path.Combine(_folder, "claves.txt"), "secreto");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(_folder, "enlace.tex"), Path.Combine(_root, "secreto.tex"));
        }
        else if (input.Contains("enlace", StringComparison.Ordinal))
        {
            return; // Crear un enlace en Windows pide permisos de administrador.
        }

        Assert.Contains(says, Assert.Throws<AgentException>(() => Run("leer", input)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\\immediate\\write18{del *}", "ejecutar programas")]
    [InlineData("\\input{../../secreto}", "fuera de la carpeta")]
    [InlineData("\\input{figuras/../../secreto}", "fuera de la carpeta")]
    [InlineData("\\newwrite\\x", "escribe archivos")]
    public void The_person_is_warned_about_risky_code(string code, string says)
    {
        var input = new JsonObject { ["motivo"] = "x", ["cambios"] = new JsonArray(new JsonObject { ["buscar"] = "Pérez", ["poner"] = code }) };
        Run("proponer", input.ToJsonString());
        Assert.Contains(Draft.Open(_path).Proposals.Single().Risks, r => r.Contains(says, StringComparison.Ordinal));
    }

    [Fact]
    public void An_ambiguous_or_missing_text_is_refused_with_a_way_out()
    {
        Assert.Contains("está 3 veces (líneas 6, 7, 9)", Assert.Throws<AgentException>(() => Run("proponer", """{"motivo":"x","cambios":[{"buscar":"width=9cm","poner":"y"}]}""")).Message, StringComparison.Ordinal);
        Assert.Contains("letra por letra", Assert.Throws<AgentException>(() => Run("proponer", """{"motivo":"x","cambios":[{"buscar":"Perez","poner":"y"}]}""")).Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Draft.Folder));
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""", "\"protocolVersion\":\"2025-06-18\"")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}""", "\"resultType\":\"complete\"")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"1900-01-01"}}}""", "-32022")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"borrar","arguments":{}}}""", "\"isError\":true")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/ca""", "-32700")]
    public void Old_and_new_agents_are_answered(string message, string says)
    {
        Assert.Contains(says, new McpServer(new Toolbox(_folder), "1").Answer(message)!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_damaged_store_is_told_and_does_not_stop_the_server()
    {
        Run("proponer", """{"motivo":"El signo","cambios":[{"buscar":"& Ruiz","poner":"\\& Ruiz"}]}""");
        var server = new McpServer(new Toolbox(_folder), "1");
        foreach (var damaged in new[] { "{\"propuestas\":[", "{}", "{\"propuestas\":[{\"numero\":\"x\"}],\"cambios\":[]}" })
        {
            File.WriteAllText(Directory.GetFiles(Draft.Folder, "*.json").Single(), damaged);
            var answer = server.Answer("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"ver","arguments":{}}}""")!;
            Assert.True((bool)answer["result"]!["isError"]!);
            Assert.Equal(damaged, File.ReadAllText(Directory.GetFiles(Draft.Folder, "*.json").Single()));
        }

        Assert.NotNull(server.Answer("""{"jsonrpc":"2.0","id":1,"method":"ping","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":7}}}"""));
    }

    [Fact]
    public void What_the_person_reviews_shows_its_control_characters() =>
        Assert.Equal("a<001B>[2K<202E>b\nc", TeXSync.Agent.Program.Visible("a\u001B[2K\u202Eb\r\nc"));
}
