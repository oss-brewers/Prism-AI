using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Tools;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Plans;

namespace Prism.Studio.Runtime.Tools;

/// <summary>The <c>http</c> source (L05, section 7): a tool described entirely by its plan. Settings: <c>method</c>, <c>url</c> with
/// <c>{placeholders}</c>, <c>query</c>, <c>headers</c>, <c>body</c> (a JSON template), <c>responsePath</c>, <c>credentialPlacement</c>
/// (<c>bearer</c>, <c>header:&lt;name&gt;</c>, <c>query:&lt;name&gt;</c>, <c>basic</c>) and <c>testArguments</c>.</summary>
public sealed partial class HttpToolSource(GuardedHttpClientFactory? clients = null) : IToolSource
{
    /// <summary>The most characters of a body a tool error or a test reports.</summary>
    public const int MaxReportedBody = 2000;

    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    /// <inheritdoc />
    public string Kind => "http";

    /// <inheritdoc />
    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""
        { "type": "object", "required": ["method", "url"], "properties": {
            "method": { "enum": ["GET", "POST", "PUT", "PATCH", "DELETE"] },
            "url": { "type": "string", "pattern": "^https?://" },
            "query": { "type": "object" }, "headers": { "type": "object" }, "body": {},
            "responsePath": { "type": "string" },
            "credentialPlacement": { "type": "string", "pattern": "^(bearer|basic|header:.+|query:.+)$" },
            "testArguments": { "type": "object" } } }
        """);

    private sealed record Settings(string Method, string Url, IReadOnlyDictionary<string, string> Query, IReadOnlyDictionary<string, string> Headers,
        JsonNode? Body, string? ResponsePath, string Placement, JsonElement? TestArguments);

    /// <inheritdoc />
    public ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(activation);
        var settings = Read(tool);
        var factory = clients ?? activation.Services.GetService<GuardedHttpClientFactory>()
                      ?? throw new AgentBuildException(new Error("studio.runtime.tool_settings", "No guarded HTTP client is registered for the http tools.", ErrorKind.Unexpected));
        return ValueTask.FromResult<AIFunction>(new PlannedFunction(tool.Descriptor, (arguments, token) => CallAsync(tool, settings, factory, activation, arguments, token)));
    }

    /// <inheritdoc />
    public async ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var function = await CreateAsync(tool, activation, ct);
        var settings = Read(tool);
        var arguments = new AIFunctionArguments(settings.TestArguments is { ValueKind: JsonValueKind.Object } test
            ? test.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone())
            : new Dictionary<string, object?>());
        try
        {
            var result = await function.InvokeAsync(arguments, ct);
            return new ToolTestResult(true, Cut(result?.ToString() ?? string.Empty)) { Status = 200 };
        }
        catch (ToolException failure)
        {
            return new ToolTestResult(false, Cut(failure.Message)) { Status = int.TryParse(failure.Code.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var status) ? status : null };
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Check(ToolPlan tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        try
        {
            _ = Read(tool);
            return [];
        }
        catch (AgentBuildException failure)
        {
            return [failure.Error.Message];
        }
    }

    private static string Cut(string text) => text.Length <= MaxReportedBody ? text : text[..MaxReportedBody];

    // The settings, and every argument of the schema placed somewhere: an argument the settings do not place is refused now, not at call time.
    private static Settings Read(ToolPlan tool)
    {
        var json = tool.Source.Settings;
        string Text(string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : null!;
        IReadOnlyDictionary<string, string> Map(string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText(), StringComparer.Ordinal)
            : new Dictionary<string, string>();

        var method = Text("method");
        var url = Text("url");
        if (method is null || url is null || !Uri.TryCreate(Placeholder().Replace(url, "x"), UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https"))
        {
            throw Invalid(tool, "needs a method and an absolute http or https url");
        }

        var settings = new Settings(method.ToUpperInvariant(), url, Map("query"), Map("headers"),
            json.TryGetProperty("body", out var body) && body.ValueKind != JsonValueKind.Null ? JsonNode.Parse(body.GetRawText()) : null,
            Text("responsePath"), Text("credentialPlacement") ?? "bearer",
            json.TryGetProperty("testArguments", out var test) ? test.Clone() : null);

        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var template in new[] { url }.Concat(settings.Query.Values).Concat(settings.Headers.Values).Concat(BodyStrings(settings.Body)))
        {
            placed.UnionWith(Placeholder().Matches(template).Select(m => m.Groups[1].Value));
        }

        var arguments = tool.Descriptor.ParameterSchema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            ? properties.EnumerateObject().Select(p => p.Name).ToList()
            : [];
        if (arguments.FirstOrDefault(a => !placed.Contains(a)) is { } unplaced)
        {
            throw Invalid(tool, $"does not place the argument '{unplaced}' in its url, query, headers or body");
        }

        if (placed.FirstOrDefault(p => !arguments.Contains(p)) is { } unknown)
        {
            throw Invalid(tool, $"uses the placeholder '{{{unknown}}}', which is not an argument of the tool");
        }

        return settings;
    }

    private static IEnumerable<string> BodyStrings(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => BodyStrings(p.Value)),
        JsonArray a => a.SelectMany(BodyStrings),
        JsonValue v when v.TryGetValue<string>(out var s) => [s],
        _ => [],
    };

    private static AgentBuildException Invalid(ToolPlan tool, string what) =>
        new(new Error("studio.runtime.tool_settings", $"The http tool '{tool.Ref}' {what}.", ErrorKind.Unprocessable));

    private static async ValueTask<object?> CallAsync(ToolPlan tool, Settings settings, GuardedHttpClientFactory factory, ToolActivation activation,
        AIFunctionArguments arguments, CancellationToken ct)
    {
        var values = arguments.Where(a => a.Value is not null).ToDictionary(a => a.Key, a => a.Value is JsonElement e ? e : JsonSerializer.SerializeToElement(a.Value), StringComparer.Ordinal);
        string? credential = null;
        if (tool.Credential is { } name)
        {
            credential = activation.ReadCredential is { } read
                ? await read(name, ct)
                : throw new ToolException("The tool's credential cannot be read here.", "http.credential");
        }

        // The host the call reaches, with its arguments placed, is one the workspace's policy allows (L08, section 4.4): asked where the host
        // of this process answers over the policy (IFlowHostPolicy), for an agent's tool and a flow's tool node alike, and refused as an
        // address the outbound guard blocks is.
        var address = Address(settings, values, credential);
        if (activation.Services.GetService<Flows.IFlowHostPolicy>() is { } hosts && !await hosts.AllowsAsync(activation.Workspace, address.Host, ct))
        {
            throw new ToolException($"The workspace's policy does not allow requests to {address.Host}.", "http.blocked");
        }

        using var request = new HttpRequestMessage(new HttpMethod(settings.Method), address);
        foreach (var (header, template) in settings.Headers)
        {
            if (Render(template, values) is { } value)
            {
                request.Headers.TryAddWithoutValidation(header, value);
            }
        }

        if (settings.Body is { } body)
        {
            request.Content = new StringContent(Fill(body.DeepClone(), values)?.ToJsonString() ?? "null", Encoding.UTF8, "application/json");
        }

        if (credential is not null)
        {
            switch (settings.Placement)
            {
                case "bearer":
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
                    break;
                case "basic":
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credential)));
                    break;
                case var p when p.StartsWith("header:", StringComparison.Ordinal):
                    request.Headers.TryAddWithoutValidation(p[7..], credential);
                    break;
            }
        }

        if (tool.Descriptor.Risk != nameof(ToolRisk.ReadOnly))
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", IdempotencyKey(activation, tool, values));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(tool.Descriptor.TimeoutSeconds));
        using var client = factory.CreateClient();
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (OperationCanceledException failure) when (!ct.IsCancellationRequested)
        {
            throw new ToolTransientException("The service did not answer in time.", "http.timeout", failure);
        }
        catch (HttpRequestException failure) when (Blocked(failure))
        {
            throw new ToolException("The address is not one a tool may reach.", "http.blocked", failure);
        }
        catch (HttpRequestException failure)
        {
            throw new ToolTransientException("The service could not be reached.", "http.unreachable", failure);
        }

        using (response)
        {
            string text;
            try
            {
                (text, _) = await CappedContent.ReadAsStringAsync(response, factory.Options.MaxResponseBytes, timeout.Token);
            }
            catch (OperationCanceledException failure) when (!ct.IsCancellationRequested)
            {
                throw new ToolTransientException("The service did not answer in time.", "http.timeout", failure);
            }

            if (credential is not null)
            {
                text = text.Replace(credential, "[secret]", StringComparison.Ordinal);
            }

            var status = (int)response.StatusCode;
            return status switch
            {
                >= 200 and < 300 => Extract(text, settings.ResponsePath),
                >= 400 and < 500 => throw new ToolException($"The service answered {status} ({response.StatusCode}): {Cut(text)}", $"http.{status}"),
                _ => throw new ToolTransientException($"The service failed with {status} ({response.StatusCode}).", $"http.{status}"),
            };
        }
    }

    private static bool Blocked(Exception failure)
    {
        for (var e = failure; e is not null; e = e.InnerException)
        {
            if (e is OutboundBlockedException)
            {
                return true;
            }
        }

        return false;
    }

    private static Uri Address(Settings settings, Dictionary<string, JsonElement> values, string? credential)
    {
        var path = Placeholder().Replace(settings.Url, m => values.TryGetValue(m.Groups[1].Value, out var value)
            ? Uri.EscapeDataString(Plain(value))
            : throw new ToolException($"The argument '{m.Groups[1].Value}' is required.", "http.argument"));
        var query = new List<string>();
        foreach (var (key, template) in settings.Query)
        {
            if (Render(template, values) is { } value)
            {
                query.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");
            }
        }

        if (credential is not null && settings.Placement.StartsWith("query:", StringComparison.Ordinal))
        {
            query.Add($"{Uri.EscapeDataString(settings.Placement[6..])}={Uri.EscapeDataString(credential)}");
        }

        return new Uri(query.Count == 0 ? path : path + (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + string.Join('&', query));
    }

    // A template whose only content is a missing argument is left out; otherwise each placeholder takes its argument's text.
    private static string? Render(string template, Dictionary<string, JsonElement> values)
    {
        var only = Placeholder().Match(template);
        if (only.Success && only.Length == template.Length && !values.ContainsKey(only.Groups[1].Value))
        {
            return null;
        }

        return Placeholder().Replace(template, m => values.TryGetValue(m.Groups[1].Value, out var value) ? Plain(value) : string.Empty);
    }

    private static JsonNode? Fill(JsonNode? node, Dictionary<string, JsonElement> values)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, child) in o.ToList())
                {
                    if (child is JsonValue v && v.TryGetValue<string>(out var s) && Placeholder().Match(s) is { Success: true } m && m.Length == s.Length
                        && !values.ContainsKey(m.Groups[1].Value))
                    {
                        o.Remove(key);
                    }
                    else
                    {
                        o[key] = Fill(child?.DeepClone(), values);
                    }
                }

                return o;
            case JsonArray a:
                return new JsonArray([.. a.Select(i => Fill(i?.DeepClone(), values))]);
            case JsonValue v when v.TryGetValue<string>(out var text):
                var whole = Placeholder().Match(text);
                return whole.Success && whole.Length == text.Length && values.TryGetValue(whole.Groups[1].Value, out var value)
                    ? JsonNode.Parse(value.GetRawText())
                    : JsonValue.Create(Render(text, values) ?? string.Empty);
            default:
                return node;
        }
    }

    private static string Plain(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.GetRawText(),
    };

    private static string Extract(string text, string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return text;
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return text;
        }

        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node switch
            {
                JsonObject o => o[segment],
                JsonArray a when int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < a.Count => a[i],
                _ => null,
            };
        }

        return node?.ToJsonString() ?? "null";
    }

    // The same call of the same run gets the same key, so that a retry by the tool's policy is recognised by the service.
    private static string IdempotencyKey(ToolActivation activation, ToolPlan tool, Dictionary<string, JsonElement> values)
    {
        var arguments = Canvas.Canonical.Text(JsonSerializer.SerializeToNode(values.OrderBy(v => v.Key, StringComparer.Ordinal).ToDictionary(v => v.Key, v => v.Value)));
        var seed = $"{activation.Run?.Value ?? Guid.NewGuid().ToString("N")}\n{tool.Descriptor.Name}\n{arguments}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..32];
    }
}
