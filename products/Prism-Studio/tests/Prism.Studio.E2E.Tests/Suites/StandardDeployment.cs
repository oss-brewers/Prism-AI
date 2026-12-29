using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.E2E.Tests.Deployment;

namespace Prism.Studio.E2E.Tests.Suites;

/// <summary>The Standard profile (deploy/standard/compose.yaml) as the requirement suites run against it (T12.5): two studio instances behind the
/// load balancer and two runtime instances, their planes over HTTP, against the images <c>./build.ps1 images</c> made, with the scripted model on
/// this machine answering each request by its own conversation. Its hosts write their logs as JSON lines and each span as a line, which the
/// suites read back with <see cref="SpansAsync"/>. Two apps are published with the development command: <c>chat</c>, an agent without tools
/// whose answer streams token by token, and <c>orders</c>, the milestone's agent whose tool waits for an approval.</summary>
internal sealed class StandardDeployment : IAsyncDisposable
{
    public const string Workspace = "acme";

    private StandardDeployment(ComposeProject project, ScriptedModelServer model, Uri address)
    {
        Project = project;
        Model = model;
        Address = address;
    }

    public ComposeProject Project { get; }

    public ScriptedModelServer Model { get; }

    /// <summary>The load balancer's address.</summary>
    public Uri Address { get; }

    /// <summary>The token each streamed answer is made of: <c>T&lt;request&gt;-&lt;n&gt;</c>, for the request whose user text is
    /// <c>&lt;request&gt;</c>.</summary>
    public static string Token(string request, int n) => $"T{request}-{n.ToString("00", CultureInfo.InvariantCulture)}";

    /// <summary>The number of tokens of a streamed answer, and the pause between them.</summary>
    public const int Tokens = 10;

    public static readonly TimeSpan TokenDelay = TimeSpan.FromMilliseconds(60);

    /// <summary>The tokens of an answer to a request whose text starts with <c>load</c>, and the pause between them: an answer of three seconds,
    /// so that two hundred streams started over two seconds are all open at once.</summary>
    public const int LoadTokens = 30;

    public static readonly TimeSpan LoadTokenDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>App keys of callers of their own, for a load of many people at once: Studio admits 30 requests a minute of one caller to an app
    /// and 8 open streams of one caller (L08, section 6), and two hundred streams are two hundred people, not one.</summary>
    public static IReadOnlyList<string> LoadKeys { get; } = [.. Enumerable.Range(0, 40).Select(n => $"suite-load-key-{n:00}-0123456789abcdef")];

    /// <summary>The order every <c>orders</c> run cancels: the one its user text names after <c>order </c>.</summary>
    public static string OrderOf(string text) => text[(text.LastIndexOf("order ", StringComparison.Ordinal) + 6)..].TrimEnd('.');

    /// <summary>Starts the profile, with <paramref name="extra"/> settings in every host, and publishes the two apps.</summary>
    public static async Task<StandardDeployment> StartAsync(string prefix, CancellationToken ct, IReadOnlyDictionary<string, string>? extra = null)
    {
        var model = await ScriptedModelServer.StartAsync(forContainers: true);
        model.Responder = Respond;
        var port = ComposeProject.FreePort();
        var project = await ComposeProject.CreateAsync(prefix, ["deploy/standard/compose.yaml"], new Dictionary<string, string>
        {
            ["PRISM_STUDIO_HTTP_PORT"] = port.ToString(CultureInfo.InvariantCulture),
        }, ct);
        try
        {
            var settings = new Dictionary<string, string>(DeploymentJourney.Settings(model))
            {
                ["Prism__Studio__Telemetry__JsonLogs"] = "true",
                ["Prism__Studio__Telemetry__LogSpans"] = "true",
            };
            for (var n = 0; n < LoadKeys.Count; n++)
            {
                settings[$"Prism__Studio__Development__Keys__{n + 10}__Key"] = LoadKeys[n];
                settings[$"Prism__Studio__Development__Keys__{n + 10}__Workspace"] = Workspace;
                settings[$"Prism__Studio__Development__Keys__{n + 10}__Kind"] = "Key";
            }
            foreach (var (key, value) in extra ?? new Dictionary<string, string>())
            {
                settings[key] = value;
            }

            var overlay = new StringBuilder("services:\n");
            foreach (var service in new[] { "studio", "runtime" })
            {
                overlay.Append("  ").Append(service).Append(":\n    extra_hosts: ['host.docker.internal:host-gateway']\n    environment:\n");
                foreach (var (key, value) in settings)
                {
                    overlay.Append("      ").Append(key).Append(": '").Append(value).Append("'\n");
                }
            }

            // Room for two hundred streams at once: each studio and runtime instance keeps a pool of its own.
            overlay.Append("  db:\n    command: ['postgres', '-c', 'max_connections=600']\n");
            var path = Path.Combine(project.Scratch, "suite.yaml");
            await File.WriteAllTextAsync(path, overlay.ToString(), ct);
            project.AddFile(path);
            await project.UpAsync(ct);
            var address = new Uri($"http://127.0.0.1:{port}");
            (await DeploymentJourney.WaitReadyAsync(address, "/health/ready", ct)).Should().Be(HttpStatusCode.OK, "the load balancer reaches a ready studio instance");
            await DeploymentJourney.PublishAsync(project, ChatPlan(), "chat", ct);
            await DeploymentJourney.PublishAsync(project, HandPublishedAgentTests.Plan(model), "orders", ct);
            await DeploymentJourney.WaitForActiveAsync(address, ct);
            return new StandardDeployment(project, model, address);
        }
        catch
        {
            await project.DisposeAsync();
            await model.DisposeAsync();
            throw;
        }
    }

    /// <summary>The scripted model's answer to a request: for <c>orders</c>, a cancellation of the order the user names and then a text; for any
    /// other, tokens that name the user's text, <see cref="Tokens"/> of them (<see cref="LoadTokens"/> for a request of the load).</summary>
    private static ScriptedModelServer.Turn Respond(JsonNode body)
    {
        var text = ScriptedModelServer.LastUserText(body);
        if (text.StartsWith("Please cancel order ", StringComparison.Ordinal))
        {
            var order = OrderOf(text);
            return ScriptedModelServer.HasToolResult(body)
                ? new ScriptedModelServer.Turn($"Order {order} is cancelled.")
                : new ScriptedModelServer.Turn(null, "cancel_order", JsonSerializer.Serialize(new { id = order }));
        }

        var (count, delay) = text.StartsWith("load", StringComparison.Ordinal) ? (LoadTokens, LoadTokenDelay) : (Tokens, TokenDelay);
        return new ScriptedModelServer.Turn(null)
        {
            Tokens = [.. Enumerable.Range(0, count).Select(n => Token(text, n) + " ")],
            Delay = delay,
        };
    }

    /// <summary>An agent without tools, on the scripted model.</summary>
    public static string ChatPlan() => JsonSerializer.Serialize(new
    {
        plan = "prism.studio/agent/1",
        name = "support--chat",
        instructions = "Answer the customer.",
        model = new { target = "openai/gpt-test" },
    });

    /// <summary>A client of the load balancer with a development key: the member's (an administrator of the workspace) or the app key.</summary>
    public HttpClient Client(string key = DeploymentJourney.MemberKey, TimeSpan? timeout = null)
    {
        var client = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 1000, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            BaseAddress = Address,
            Timeout = timeout ?? TimeSpan.FromSeconds(60),
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    /// <summary>Sends a request to a route of the workspace and returns its status and its body (default when it has none).</summary>
    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri($"/api/v1/workspaces/{Workspace}/{path}", UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        return (response.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonElement.Parse(text) : default);
    }

    /// <summary>Makes a solution and a design of the kind, and returns the design's path under the workspace.</summary>
    public static async Task<string> DesignAsync(HttpClient client, string solution, string design, string kind, CancellationToken ct)
    {
        var (made, body) = await SendAsync(client, HttpMethod.Post, "solutions", new { slug = solution, name = solution }, ct);
        made.Should().Be(HttpStatusCode.Created, body.ToString());
        var (designed, view) = await SendAsync(client, HttpMethod.Post, $"solutions/{solution}/designs", new { slug = design, name = design, kind }, ct);
        designed.Should().Be(HttpStatusCode.Created, view.ToString());
        return $"solutions/{solution}/designs/{design}";
    }

    /// <summary>Saves a document over the draft's current hash, and returns the new hash.</summary>
    public static async Task<string> SaveAsync(HttpClient client, string design, object document, CancellationToken ct)
    {
        var (_, draft) = await SendAsync(client, HttpMethod.Get, $"{design}/draft", null, ct);
        var (saved, result) = await SendAsync(client, HttpMethod.Put, $"{design}/draft", new { baseHash = draft.GetProperty("documentHash").GetString(), document }, ct);
        saved.Should().Be(HttpStatusCode.OK, result.ToString());
        return result.GetProperty("documentHash").GetString()!;
    }

    /// <summary>A flow of <paramref name="nodes"/> steps: a start and a chain of messages.</summary>
    public static object Flow(int nodes, string text) => new
    {
        schemaVersion = "2.0",
        kind = "flow",
        nodes = new object[] { new { id = "begin", type = "begin", config = new { mode = "task" } } }
            .Concat(Enumerable.Range(1, nodes - 1).Select(i => (object)new { id = $"m{i}", type = "message", config = new { text = $"{text} {i}" } }))
            .ToArray(),
        edges = Enumerable.Range(1, nodes - 1).Select(i => (object)new { from = i == 1 ? "begin" : $"m{i - 1}", to = $"m{i}" }).ToArray(),
    };

    /// <summary>A span a host wrote as a log line (<c>SpanLog</c>): its name, source, trace, span, parent, linked traces, start and attributes.</summary>
    public sealed record Span(string Service, string Name, string Source, string Trace, string Id, string Parent, IReadOnlyList<string> Links, DateTimeOffset Start,
        double Milliseconds, IReadOnlyDictionary<string, string?> Attributes);

    /// <summary>The spans the services' hosts wrote so far, read from their logs.</summary>
    public async Task<IReadOnlyList<Span>> SpansAsync(CancellationToken ct, params string[] services)
    {
        var spans = new List<Span>();
        foreach (var service in services.Length == 0 ? ["studio", "runtime"] : services)
        {
            var (_, logs) = await Project.ComposeAsync(ct, "logs", "--no-color", "--no-log-prefix", service);
            spans.AddRange(ParseSpans(service, logs));
        }

        return spans;
    }

    /// <summary>The span lines among a host's log lines.</summary>
    public static IEnumerable<Span> ParseSpans(string service, string logs)
    {
        foreach (var raw in logs.Split('\n'))
        {
            var line = raw.Trim();
            var start = line.IndexOf('{', StringComparison.Ordinal);
            if (start < 0 || !line.Contains("\"Prism.Studio.Spans\"", StringComparison.Ordinal))
            {
                continue;
            }

            JsonElement json;
            try
            {
                json = JsonElement.Parse(line[start..]);
            }
            catch (JsonException)
            {
                continue;
            }

            if (!json.TryGetProperty("State", out var state) || !state.TryGetProperty("SpanId", out _))
            {
                continue;
            }

            var attributes = JsonSerializer.Deserialize<Dictionary<string, string?>>(state.GetProperty("Attributes").GetString()!) ?? [];
            var links = state.GetProperty("Links").GetString() is { Length: > 0 } text ? text.Split(',') : [];
            yield return new Span(service, state.GetProperty("Span").GetString()!, state.GetProperty("Source").GetString()!, state.GetProperty("Trace").GetString()!,
                state.GetProperty("SpanId").GetString()!, state.GetProperty("ParentId").GetString() ?? string.Empty, links,
                DateTimeOffset.Parse(state.GetProperty("Start").GetString()!, CultureInfo.InvariantCulture),
                state.GetProperty("Milliseconds") is { ValueKind: JsonValueKind.Number } number ? number.GetDouble()
                    : double.Parse(state.GetProperty("Milliseconds").GetString()!, CultureInfo.InvariantCulture), attributes);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Project.DisposeAsync();
        await Model.DisposeAsync();
    }
}
