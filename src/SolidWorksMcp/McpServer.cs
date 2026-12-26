using System.Runtime.InteropServices;
using System.Text.Json;

namespace SolidWorksMcp;

internal sealed partial class McpServer(SolidWorksSession session)
{
    private static readonly string[] ProtocolVersions =
        ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly Dictionary<string,DesignTool> Designs = BuildDesignTools();
    private static readonly object[] Tools =
    [
        .. Designs.Values.Select(t => t.Descriptor),
        DescribeTool("sw_status", "Check connected version, GB templates, units and optional Toolbox capability. Does not expose active document names or paths.", true)
    ];

    public void Run(TextReader input, TextWriter output)
    {
        while (input.ReadLine() is { } line)
        {
            object? response;
            try
            {
                using var message = JsonDocument.Parse(line);
                response = Dispatch(message.RootElement);
                if (response is not null)
                    output.WriteLine(JsonSerializer.Serialize(response, JsonOptions));
            }
            catch (JsonException)
            {
                output.WriteLine(JsonSerializer.Serialize(Error(null, -32700, "Parse error"), JsonOptions));
            }
            output.Flush();
        }
    }

    private object? Dispatch(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object)
            return Error(null, -32600, "Invalid request");

        var hasId = message.TryGetProperty("id", out var id);
        if (hasId && id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
            return Error(null, -32600, "Invalid request ID");

        if (StringProperty(message, "jsonrpc") != "2.0" || StringProperty(message, "method") is not { } method)
            return Error(hasId ? id : null, -32600, "Invalid request");

        if (!hasId)
            return null;

        message.TryGetProperty("params", out var parameters);
        return method switch
        {
            "initialize" => Initialize(id, parameters),
            "ping" => Result(id, new { }),
            "tools/list" => Result(id, new { tools = Tools }),
            "tools/call" => CallTool(id, parameters),
            _ => Error(id, -32601, "Method not found")
        };
    }

    private static object Initialize(JsonElement id, JsonElement parameters)
    {
        if (StringProperty(parameters, "protocolVersion") is not { } requestedVersion)
            return Error(id, -32602, "initialize requires a protocolVersion");

        return Result(id, new
        {
            protocolVersion = ProtocolVersions.Contains(requestedVersion) ? requestedVersion : ProtocolVersions[0],
            serverInfo = new { name = "solidworks-mcp", version = typeof(McpServer).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0] },
            capabilities = new { tools = new { } }
        });
    }

    private object CallTool(JsonElement id, JsonElement parameters)
    {
        var name = StringProperty(parameters, "name");
        if (name is null) return Error(id, -32602, "Missing tool name");
        Designs.TryGetValue(name, out var design);
        if (design is null && name != "sw_status")
            return Error(id, -32602, "Unknown SOLIDWORKS tool");
        if (parameters.ValueKind != JsonValueKind.Object) return Error(id, -32602, "Expected tool parameters");
        parameters.TryGetProperty("arguments", out var arguments);
        if (design is null && arguments.ValueKind != JsonValueKind.Undefined
            && (arguments.ValueKind != JsonValueKind.Object || arguments.EnumerateObject().Any()))
            return Error(id, -32602, "This tool accepts an empty arguments object");
        try
        {
            object data = design is null ? session.ReadStatus() : design.Execute(session, arguments);
            return Result(id, new
            {
                content = new[] { new { type = "text", text = JsonSerializer.Serialize(data, JsonOptions) } },
                structuredContent = data
            });
        }
        catch (JsonException error) { return Error(id, -32602, error.Message); }
        catch (Exception error) when (error is InvalidOperationException or COMException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or OverflowException or InvalidCastException or KeyNotFoundException or MissingMethodException or TypeLoadException or DllNotFoundException)
        {
            Console.Error.WriteLine($"{name}: {error.GetType().Name}");
            var message = error is COMException ? $"COM 0x{error.HResult:X8}: {error.Message}" : error.Message;
            return Result(id, new { isError = true, content = new[] { new { type = "text", text = message } } });
        }
    }

    private static object DescribeTool(string name, string description, bool readOnly, object? schema = null) => new
    {
        name,
        description,
        inputSchema = schema ?? new { type = "object", properties = new { }, additionalProperties = false },
        annotations = new { readOnlyHint = readOnly, destructiveHint = false, idempotentHint = readOnly, openWorldHint = false }
    };

    private static string? StringProperty(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static object Result(JsonElement id, object result) => new { jsonrpc = "2.0", id, result };

    private static object Error(JsonElement? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };
}
