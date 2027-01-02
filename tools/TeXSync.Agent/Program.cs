using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeXSync.Agent;

/// <summary>
/// <c>texsync-agente mcp carpeta</c> lo arranca un agente. Las mismas acciones se pueden pedir sueltas:
/// <c>texsync-agente problemas carpeta '{"seccion":"2"}'</c>. La persona decide con <c>texsync-agente revisar documento.tex</c>.
/// </summary>
internal static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            switch (args)
            {
                case ["mcp", var folder] when Directory.Exists(folder):
                    using (var output = Console.OpenStandardOutput())
                    {
                        new McpServer(new Toolbox(folder), Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0").Run(Console.OpenStandardInput(), output);
                    }

                    return 0;
                case ["revisar", var document] when File.Exists(document):
                    return Review(Path.GetFullPath(document));
                case [var action, var folder, .. var rest] when Toolbox.Actions.Any(a => a.Name == action) && Directory.Exists(folder):
                    var input = rest is [var given] ? (given == "-" ? Console.In.ReadToEnd() : given) : "{}";
                    Console.WriteLine(new Toolbox(folder).Run(action, JsonNode.Parse(input) as JsonObject ?? []));
                    return 0;
                default:
                    Console.Error.WriteLine("Uso:\n  texsync-agente mcp CARPETA\n  texsync-agente revisar DOCUMENTO.tex\n" + string.Join('\n', Toolbox.Actions.Select(a => $"  texsync-agente {a.Name} CARPETA ['{{…}}' | -]\n      {a.Description}")));
                    return 2;
            }
        }
        catch (Exception exception) when (exception is AgentException or IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    /// <summary>
    /// Los signos de control, a la vista: con ellos una propuesta podría mover el cursor o voltear el texto y enseñar a la
    /// persona algo distinto de lo que acepta.
    /// </summary>
    internal static string Visible(string text) => string.Concat(text.Select(c =>
        c is '\n' or '\t' || (c != '\r' && !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format) ? c.ToString()
        : c == '\r' ? string.Empty : $"<{(int)c:X4}>"));

    /// <summary>Enseña cada propuesta y pregunta. Solo desde una ventana de verdad, donde contesta una persona.</summary>
    private static int Review(string path)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            throw new AgentException("Esto lo decide la persona, en su propia ventana de comandos.");
        }

        var (_, draft) = new Toolbox(Path.GetDirectoryName(path)!).Open(path);
        if (draft.Proposals.Count == 0)
        {
            Console.WriteLine("No hay propuestas pendientes.");
            return 0;
        }

        var outline = new Outline(draft.Original);
        var accepted = new HashSet<int>();
        foreach (var proposal in draft.Proposals.ToList())
        {
            var changes = draft.Changes.Where(c => c.Proposal == proposal.Number).ToList();
            Console.WriteLine($"\nPropuesta {proposal.Number}: {Visible(proposal.Reason)}");
            foreach (var risk in proposal.Risks)
            {
                Console.WriteLine("  ¡Atención! " + risk);
            }

            foreach (var change in changes.Take(20))
            {
                var line = outline.LineAt(change.Start);
                var (start, end) = (outline.StartOf(line), Math.Max(outline.EndOf(line), change.Start + change.Old.Length));
                Console.WriteLine($"  línea {line}\n    - {Visible(draft.Original[start..end])}\n    + {Visible(draft.Original[start..change.Start] + change.New + draft.Original[(change.Start + change.Old.Length)..end])}");
            }

            if (changes.Count > 20)
            {
                Console.WriteLine($"  … y {changes.Count - 20} cambios más");
            }

            Console.Write("¿La aceptas? (s = sí, n = no, Enter = después) ");
            switch (Console.ReadLine()?.Trim().ToLowerInvariant())
            {
                case "s" or "si" or "sí":
                    accepted.Add(proposal.Number);
                    break;
                case "n" or "no":
                    draft.Withdraw(proposal.Number);
                    break;
            }
        }

        if (accepted.Count > 0)
        {
            Console.WriteLine($"\nListo: {Path.GetFileName(path)} cambiado. Copia de cómo estaba: {draft.Accept(accepted)}");
        }

        return 0;
    }
}
