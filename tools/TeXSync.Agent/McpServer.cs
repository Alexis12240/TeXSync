using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TeXSync.Agent;

/// <summary>
/// MCP por la entrada y la salida del programa: un mensaje JSON por línea. Habla la versión sin conexión de 2026-07-28 y
/// las anteriores, que empiezan con <c>initialize</c>, porque cada agente se actualiza a su ritmo.
/// </summary>
public sealed class McpServer(Toolbox toolbox, string version)
{
    private const string Now = "2026-07-28";
    private const string Meta = "io.modelcontextprotocol/";
    private static readonly string[] Older = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    /// <summary>Las letras con acento van tal cual: escapadas ocuparían seis veces más.</summary>
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public void Run(Stream input, Stream output)
    {
        using var reader = new StreamReader(input, new UTF8Encoding(false));
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && Answer(line) is { } answer)
            {
                output.Write(Encoding.UTF8.GetBytes(answer.ToJsonString(Plain) + "\n"));
                output.Flush();
            }
        }
    }

    internal JsonObject? Answer(string line)
    {
        JsonObject? message;
        try
        {
            message = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return Error(null, -32700, "No es JSON.");
        }

        if (message?["method"] is not JsonValue method || !method.TryGetValue<string>(out var name))
        {
            return Error(message?["id"], -32600, "Falta el método.");
        }

        if (message["id"] is not { } id)
        {
            return null; // Un aviso: no se contesta.
        }

        var parameters = message["params"] as JsonObject ?? [];
        var asked = (parameters["_meta"] as JsonObject)?[Meta + "protocolVersion"]?.ToString();
        if (asked is not null and not Now)
        {
            var error = Error(id, -32022, "Unsupported protocol version");
            error["error"]!["data"] = new JsonObject { ["supported"] = new JsonArray(Now), ["requested"] = asked };
            return error;
        }

        try
        {
            JsonObject? result = name switch
            {
                "server/discover" => Lasting(new JsonObject { ["supportedVersions"] = new JsonArray(Now), ["capabilities"] = Capabilities(), ["instructions"] = Toolbox.Instructions }),
                "initialize" => new JsonObject
                {
                    ["protocolVersion"] = (string?)parameters["protocolVersion"] is { } wanted && Older.Contains(wanted) ? wanted : Older[0],
                    ["capabilities"] = Capabilities(),
                    ["serverInfo"] = Identity(),
                    ["instructions"] = Toolbox.Instructions,
                },
                "ping" => [],
                "tools/list" => Lasting(new JsonObject { ["tools"] = new JsonArray([.. Toolbox.Actions.Select(Describe)]) }),
                "tools/call" => Call(parameters),
                _ => null,
            };
            if (result is null)
            {
                return Error(id, -32601, $"No existe el método {name}.");
            }

            if (asked is not null)
            {
                result["resultType"] = "complete";
                result["_meta"] = new JsonObject { [Meta + "serverInfo"] = Identity() };
            }

            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };
        }
        catch (InvalidOperationException exception)
        {
            return Error(id, -32602, exception.Message);
        }
    }

    private JsonObject Call(JsonObject parameters)
    {
        var (text, failed) = (string.Empty, false);
        try
        {
            text = toolbox.Run((string?)parameters["name"] ?? string.Empty, parameters["arguments"] as JsonObject ?? []);
        }
        catch (Exception exception) when (exception is AgentException or IOException or UnauthorizedAccessException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            // Un error dentro del resultado lo lee el agente y puede corregirse; uno del protocolo, no.
            (text, failed) = (exception.Message, true);
        }

        return new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = failed };
    }

    private static JsonNode Describe((string Name, string Description, bool ReadOnly, string Schema) action) => new JsonObject
    {
        ["name"] = action.Name,
        ["description"] = action.Description,
        ["inputSchema"] = JsonNode.Parse(action.Schema),
        ["annotations"] = new JsonObject { ["readOnlyHint"] = action.ReadOnly, ["destructiveHint"] = false, ["openWorldHint"] = false },
    };

    private static JsonObject Capabilities() => new() { ["tools"] = new JsonObject() };

    private JsonObject Identity() => new() { ["name"] = "texsync", ["version"] = version };

    private static JsonObject Lasting(JsonObject result)
    {
        result["ttlMs"] = 3_600_000;
        result["cacheScope"] = "public";
        return result;
    }

    private static JsonObject Error(JsonNode? id, int code, string says) =>
        new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = says } };
}
