using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents;
using Prism.Agents.Tools;
using Prism.Gateway.Hosting;
using Prism.Studio.Artefacts;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Plans;
using Prism.Studio.Runtime.Secrets;
using Prism.Studio.Runtime.Tools;

namespace Prism.Studio.Runtime.Tests;

/// <summary>A service on 127.0.0.1 for the http tools: it answers what it was sent, statuses on demand, a slow answer and redirects.</summary>
public sealed class StubService : IAsyncLifetime
{
    private WebApplication? _app;

    public Uri Address { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();
        _app.MapMethods("/orders/{id}", ["GET", "POST", "DELETE"], async (HttpContext http, string id) =>
        {
            using var reader = new StreamReader(http.Request.Body);
            var body = await reader.ReadToEndAsync();
            return Results.Json(new
            {
                id,
                method = http.Request.Method,
                query = http.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString()),
                authorization = http.Request.Headers.Authorization.ToString(),
                apiKey = http.Request.Headers["X-Api-Key"].ToString(),
                region = http.Request.Headers["X-Region"].ToString(),
                idempotency = http.Request.Headers["Idempotency-Key"].ToString(),
                body = body.Length == 0 ? null : JsonNode.Parse(body),
                data = new { items = new[] { new { name = "first" } } },
            });
        });
        _app.MapGet("/status/{code:int}", (int code) => Results.Text(new string('x', 3000), statusCode: code));
        _app.MapGet("/slow", async (CancellationToken ct) => { await Task.Delay(TimeSpan.FromSeconds(10), ct); return Results.Ok(); });
        _app.MapGet("/redirect-private", () => Results.Redirect("http://10.255.255.1/orders/1"));
        _app.MapGet("/redirect-home", (HttpContext http) => Results.Redirect($"http://localhost:{http.Connection.LocalPort}/orders/1"));
        _app.MapGet("/redirect-ok", () => Results.Redirect("/orders/7"));
        _app.MapGet("/echo-secret", (HttpContext http) => Results.Text($"you sent {http.Request.Headers.Authorization}"));
        await _app.StartAsync();
        Address = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}

/// <summary>Builds tool plans and calls them.</summary>
internal static class Http
{
    public static readonly GuardedHttpClientFactory Clients = Guarded("127.0.0.1");

    public static GuardedHttpClientFactory Guarded(params string[] allowed)
    {
        var options = new OutboundHttpOptions();
        foreach (var host in allowed)
        {
            options.AllowedHosts.Add(host);
        }

        return new GuardedHttpClientFactory(options);
    }

    public static ToolPlan Tool(object settings, string risk = "ReadOnly", object? parameters = null, string? credential = null, int timeoutSeconds = 5) =>
        new("orders", "h")
        {
            Source = new ToolSourcePlan("http") { Settings = JsonSerializer.SerializeToElement(settings) },
            Descriptor = new ToolDescriptorPlan
            {
                Name = "orders_tool",
                Description = "Calls the orders service.",
                Risk = risk,
                TimeoutSeconds = timeoutSeconds,
                ParameterSchema = JsonSerializer.SerializeToElement(parameters ?? new { type = "object", properties = new { id = new { type = "string" } } }),
            },
            Credential = credential,
        };

    public static ToolActivation Activation(string? secret = "s3cr3t-marker-value", string run = "run_1") =>
        new(new WorkspaceId("acme"), new ServiceCollection().BuildServiceProvider())
        {
            Run = new RunId(run),
            ReadCredential = secret is null ? null : (_, _) => ValueTask.FromResult(secret),
        };

    public static async Task<JsonElement> CallAsync(ToolPlan tool, object arguments, ToolActivation? activation = null, GuardedHttpClientFactory? clients = null)
    {
        var function = await new HttpToolSource(clients ?? Clients).CreateAsync(tool, activation ?? Activation(), CancellationToken.None);
        var result = await function.InvokeAsync(new AIFunctionArguments(JsonSerializer.SerializeToElement(arguments).EnumerateObject()
            .ToDictionary(p => p.Name, p => (object?)p.Value.Clone())), CancellationToken.None);
        return JsonElement.Parse(result!.ToString()!);
    }
}

/// <summary>T2.3: the http source binds arguments, guards its address and its redirects, places the credential read at the last moment, and maps
/// statuses to results, tool errors and transient failures (L05, section 7).</summary>
public sealed class HttpToolSourceTests(StubService stub) : IClassFixture<StubService>
{
    private string Url(string path) => new Uri(stub.Address, path).ToString();

    [Fact]
    public async Task Arguments_are_bound_to_the_path_the_query_a_header_and_the_body()
    {
        var tool = Http.Tool(new
        {
            method = "POST",
            url = Url("/orders/{id}"),
            query = new Dictionary<string, string> { ["limit"] = "{limit}", ["fixed"] = "1" },
            headers = new Dictionary<string, string> { ["X-Region"] = "{region}" },
            body = new { order = "{id}", count = "{count}", note = "cancel {id} now", missing = "{note}" },
        }, risk: "StateChanging", parameters: new
        {
            type = "object",
            properties = new { id = new { type = "string" }, limit = new { type = "integer" }, region = new { type = "string" }, count = new { type = "integer" }, note = new { type = "string" } },
        });
        var answer = await Http.CallAsync(tool, new { id = "a b#1", region = "eu", count = 3 });
        answer.GetProperty("id").GetString().Should().Be("a b#1");
        answer.GetProperty("query").GetProperty("fixed").GetString().Should().Be("1");
        answer.GetProperty("query").TryGetProperty("limit", out _).Should().BeFalse();
        answer.GetProperty("region").GetString().Should().Be("eu");
        var body = answer.GetProperty("body");
        body.GetProperty("order").GetString().Should().Be("a b#1");
        body.GetProperty("count").GetInt32().Should().Be(3);
        body.GetProperty("note").GetString().Should().Be("cancel a b#1 now");
        body.TryGetProperty("missing", out _).Should().BeFalse();
    }

    [Fact]
    public async Task A_response_path_cuts_the_answer() =>
        (await Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/orders/{id}"), responsePath = "data.items.0" }), new { id = "1" }))
            .GetProperty("name").GetString().Should().Be("first");

    [Theory]
    [InlineData("bearer", "authorization", "Bearer s3cr3t-marker-value")]
    [InlineData("header:X-Api-Key", "apiKey", "s3cr3t-marker-value")]
    [InlineData("basic", "authorization", "Basic czNjcjN0LW1hcmtlci12YWx1ZQ==")]
    public async Task The_credential_is_placed_as_the_settings_say(string placement, string field, string expected)
    {
        var answer = await Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/orders/{id}"), credentialPlacement = placement }, credential: "orders-api"), new { id = "1" });
        // The service saw the credential; the tool's result shows the place, with the value taken out.
        answer.GetProperty(field).GetString().Should().Be(expected.Replace("s3cr3t-marker-value", "[secret]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_credential_in_the_query_reaches_the_service() =>
        (await Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/orders/{id}"), credentialPlacement = "query:key" }, credential: "orders-api"), new { id = "1" }))
            .GetProperty("query").GetProperty("key").GetString().Should().Be("[secret]");

    [Fact]
    public async Task A_tool_that_is_not_read_only_sends_a_stable_idempotency_key()
    {
        var tool = Http.Tool(new { method = "DELETE", url = Url("/orders/{id}") }, risk: "Destructive");
        var first = (await Http.CallAsync(tool, new { id = "1" })).GetProperty("idempotency").GetString();
        var again = (await Http.CallAsync(tool, new { id = "1" })).GetProperty("idempotency").GetString();
        var other = (await Http.CallAsync(tool, new { id = "2" })).GetProperty("idempotency").GetString();
        first.Should().HaveLength(32).And.Be(again).And.NotBe(other);
        (await Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/orders/{id}") }), new { id = "1" })).GetProperty("idempotency").GetString().Should().BeEmpty();
    }

    [Fact]
    public async Task A_client_error_is_a_tool_error_with_the_status_and_a_cut_body()
    {
        var failure = await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/status/{id}") }), new { id = "404" }))
            .Should().ThrowAsync<ToolException>();
        failure.Which.Code.Should().Be("http.404");
        failure.Which.Should().NotBeOfType<ToolTransientException>();
        failure.Which.Message.Length.Should().BeLessThan(2100);
    }

    [Fact]
    public async Task A_server_error_and_a_timeout_are_transient()
    {
        (await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/status/{id}") }), new { id = "503" }))
            .Should().ThrowAsync<ToolTransientException>()).Which.Code.Should().Be("http.503");
        (await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/slow") }, parameters: new { type = "object" }, timeoutSeconds: 1), new { }))
            .Should().ThrowAsync<ToolTransientException>()).Which.Code.Should().Be("http.timeout");
    }

    [Fact]
    public async Task A_private_address_is_refused_and_so_is_a_redirect_to_one()
    {
        var empty = new { type = "object" };
        (await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/orders/1") }, parameters: empty), new { }, clients: Http.Guarded()))
            .Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http.blocked");
        (await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/redirect-private") }, parameters: empty), new { }))
            .Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http.blocked");
        (await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/redirect-home") }, parameters: empty), new { }))
            .Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http.blocked");
        (await Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/redirect-ok") }, parameters: empty), new { })).GetProperty("id").GetString().Should().Be("7");
    }

    [Fact]
    public async Task An_unreachable_service_is_transient() =>
        (await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = "http://127.0.0.1:1/x" }, parameters: new { type = "object" }), new { }))
            .Should().ThrowAsync<ToolTransientException>()).Which.Code.Should().Be("http.unreachable");

    [Fact]
    public async Task An_argument_the_settings_do_not_place_is_refused_when_the_tool_is_made()
    {
        var source = new HttpToolSource(Http.Clients);
        var unplaced = Http.Tool(new { method = "GET", url = Url("/orders/1") });
        await FluentActions.Awaiting(async () => await source.CreateAsync(unplaced, Http.Activation(), CancellationToken.None))
            .Should().ThrowAsync<AgentBuildException>().WithMessage("*does not place the argument 'id'*");
        var unknown = Http.Tool(new { method = "GET", url = Url("/orders/{id}/{other}") });
        await FluentActions.Awaiting(async () => await source.CreateAsync(unknown, Http.Activation(), CancellationToken.None))
            .Should().ThrowAsync<AgentBuildException>().WithMessage("*placeholder '{other}'*");
        var relative = Http.Tool(new { method = "GET", url = "/orders/{id}" });
        await FluentActions.Awaiting(async () => await source.CreateAsync(relative, Http.Activation(), CancellationToken.None))
            .Should().ThrowAsync<AgentBuildException>().WithMessage("*absolute http or https url*");
    }

    [Fact]
    public async Task A_missing_path_argument_and_an_unreadable_credential_are_tool_errors()
    {
        (await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/orders/{id}") }), new { }))
            .Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http.argument");
        (await FluentActions.Awaiting(() => Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/orders/{id}") }, credential: "orders-api"), new { id = "1" }, Http.Activation(secret: null)))
            .Should().ThrowAsync<ToolException>()).Which.Code.Should().Be("http.credential");
    }

    [Fact]
    public async Task A_test_reports_the_outcome_and_the_status_never_more_than_2000_characters()
    {
        var source = new HttpToolSource(Http.Clients);
        var ok = await source.TestAsync(Http.Tool(new { method = "GET", url = Url("/orders/{id}"), testArguments = new { id = "9" } }), Http.Activation(), CancellationToken.None);
        ok.Succeeded.Should().BeTrue();
        ok.Status.Should().Be(200);
        var failed = await source.TestAsync(Http.Tool(new { method = "GET", url = Url("/status/{id}"), testArguments = new { id = "401" } }), Http.Activation(), CancellationToken.None);
        failed.Succeeded.Should().BeFalse();
        failed.Status.Should().Be(401);
        failed.Message.Length.Should().BeLessThanOrEqualTo(HttpToolSource.MaxReportedBody);
    }

    [Fact]
    public void The_source_says_its_kind_and_its_settings()
    {
        var source = new HttpToolSource();
        source.Kind.Should().Be("http");
        source.SettingsSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("method", "url");
    }
}

/// <summary>T2.3: the descriptor a model sees is the plan's, whatever the source; the sources are found by kind.</summary>
public sealed class PlannedFunctionTests
{
    private static readonly ToolDescriptorPlan Descriptor = new()
    {
        Name = "lookup",
        Description = "Finds an order.",
        Risk = "ReadOnly",
        TimeoutSeconds = 9,
        MaxResultBytes = 100,
        OnOverflow = "Store",
        ParameterSchema = JsonElement.Parse("""{ "type": "object", "properties": { "id": { "type": "string" } } }"""),
        ParallelSafe = false,
        CredentialKinds = ["bearer"],
    };

    [Fact]
    public async Task A_sources_function_is_seen_through_the_plans_descriptor()
    {
        var inner = AIFunctionFactory.Create((string id) => $"order {id}", "internal_name", "An internal description.");
        var planned = PlannedFunction.Wrap(Descriptor, inner);
        planned.Name.Should().Be("lookup");
        planned.Description.Should().Be("Finds an order.");
        planned.JsonSchema.GetRawText().Should().Be(Descriptor.ParameterSchema.GetRawText());
        (await planned.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["id"] = "7" }), CancellationToken.None))!.ToString().Should().Contain("order 7");
        PlannedFunction.Wrap(Descriptor, planned).Should().BeSameAs(planned);
    }

    [Fact]
    public void Prism_agents_is_told_the_plans_risk_and_limits()
    {
        var descriptor = PlannedToolProvider.Descriptor(Descriptor);
        descriptor.Risk.Should().Be(ToolRisk.ReadOnly);
        descriptor.Timeout.Should().Be(TimeSpan.FromSeconds(9));
        descriptor.MaxResultBytes.Should().Be(100);
        descriptor.OnOverflow.Should().Be(ResultOverflow.Store);
        descriptor.ParallelSafe.Should().BeFalse();
        descriptor.CredentialKinds.Should().Equal("bearer");
    }

    [Fact]
    public void Two_sources_of_one_kind_are_a_configuration_error()
    {
        var registry = new ToolSourceRegistry([new HttpToolSource(), new BuiltinToolSource()]);
        registry.Kinds.Should().BeEquivalentTo("http", "builtin");
        registry.For("openapi").Should().BeNull();
        FluentActions.Invoking(() => new ToolSourceRegistry([new HttpToolSource(), new HttpToolSource()])).Should().Throw<InvalidOperationException>().WithMessage("*'http'*");
    }

    [Fact]
    public async Task A_builtin_tool_must_name_one_of_the_built_in_tools()
    {
        var source = new BuiltinToolSource();
        source.SettingsSchema.GetProperty("required")[0].GetString().Should().Be("tool");
        var tool = new ToolPlan("x", "h") { Source = new ToolSourcePlan("builtin") { Settings = JsonElement.Parse("""{ "tool": "rm_rf" }""") }, Descriptor = Descriptor };
        await FluentActions.Awaiting(async () => await source.CreateAsync(tool, Http.Activation(), CancellationToken.None)).Should().ThrowAsync<AgentBuildException>();
        (await source.TestAsync(tool with { Source = new ToolSourcePlan("builtin") { Settings = JsonElement.Parse("""{ "tool": "file_list" }""") } }, Http.Activation(), CancellationToken.None))
            .Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task A_tool_of_a_source_the_runtime_lacks_is_refused_and_one_marked_always_waits_for_a_person()
    {
        var plan = Plans.Fixture("tools");
        await FluentActions.Awaiting(async () => await new AgentPlanBuilderV1([], new ToolSourceRegistry([])).BuildAsync(Plans.Artefact(plan), CancellationToken.None))
            .Should().ThrowAsync<AgentBuildException>().Where(e => e.Error.Code == AgentPlanBuilderV1.UnknownToolSource);
        var definition = await new AgentPlanBuilderV1([], new ToolSourceRegistry([new HttpToolSource(Http.Clients)])).BuildAsync(Plans.Artefact(plan), CancellationToken.None);
        definition.Approvals.Rules.Should().ContainSingle();
    }
}

/// <summary>T2.3: the redaction of the secrets a run resolved.</summary>
public sealed class SecretRedactionTests
{
    private sealed class Provider(string value) : ISecretProvider
    {
        public List<(string Name, string? Tenant)> Reads { get; } = [];

        public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct)
        {
            Reads.Add((reference.Name, tenant));
            return ValueTask.FromResult(new SecretValue(value));
        }
    }

    [Fact]
    public async Task A_secret_is_read_under_the_workspaces_name_and_then_redacted_everywhere()
    {
        var provider = new Provider("s3cr3t-marker-value");
        var resolved = new ResolvedSecrets();
        var reader = new SecretReader(provider, resolved);
        (await reader.ReadAsync(new WorkspaceId("acme"), "orders-api", CancellationToken.None)).Should().Be("s3cr3t-marker-value");
        provider.Reads.Should().Equal(("studio/acme/orders-api", "acme"));
        var redactor = new StudioSecretRedactor(resolved);
        redactor.Redact("token s3cr3t-marker-value here", new Prism.Agents.Security.RedactionContext(Prism.Agents.Security.RedactionPurpose.Persistence, new Prism.Agents.Tenancy.TenantId("acme")))
            .Should().Be("token [secret:orders-api] here");
        resolved.Add("short", "abc");
        resolved.Redact("abc").Should().Be("abc");
        await FluentActions.Awaiting(async () => await new MissingSecretReader().ReadAsync(new WorkspaceId("acme"), "x", CancellationToken.None)).Should().ThrowAsync<ToolException>();
    }
}

/// <summary>T2.3, runtime and security: an agent calls a tool described entirely by its plan, with its credential read at the last moment; a tool
/// marked "always" raises an approval; the credential appears in no log, event or tool result.</summary>
[Trait("Category", "Runtime")]
public sealed class HttpToolRuntimeTests(StubService stub) : IClassFixture<StubService>
{
    private const string Marker = "s3cr3t-marker-value";

    private sealed class Provider : ISecretProvider
    {
        public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct) => ValueTask.FromResult(new SecretValue(Marker));
    }

    private sealed class Capture : ILoggerProvider
    {
        public StringBuilder Text { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(Text);

        public void Dispose()
        {
        }

        private sealed class Logger(StringBuilder text) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (text)
                {
                    text.AppendLine(formatter(state, exception)).AppendLine(exception?.ToString());
                }
            }
        }
    }

    private PublishedArtefact Agent(string path, string approval = "policy", string risk = "ReadOnly")
    {
        var plan = Plans.Minimal(p =>
        {
            p["model"] = new JsonObject { ["target"] = "scripted/chat" };
            p["tools"] = new JsonArray(new JsonObject
            {
                ["ref"] = "orders",
                ["hash"] = "h",
                ["source"] = new JsonObject { ["kind"] = "http", ["settings"] = new JsonObject { ["method"] = "GET", ["url"] = new Uri(stub.Address, path).ToString() + "{id}", ["credentialPlacement"] = "bearer" } },
                ["descriptor"] = new JsonObject
                {
                    ["name"] = "lookup_order",
                    ["description"] = "Finds an order.",
                    ["risk"] = risk,
                    ["parameterSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["id"] = new JsonObject { ["type"] = "string" } } },
                },
                ["credential"] = "orders-api",
                ["approval"] = approval,
            });
        });
        return Plans.Artefact(plan);
    }

    private static async Task<(Prism.Agents.Testing.AgentTestHost Host, Capture Logs)> HostAsync(PublishedArtefact artefact, CancellationToken ct)
    {
        var logs = new Capture();
        var host = await Prism.Agents.Testing.AgentTestHost.Create()
            .WithTenant("acme")
            .WithModel("chat", Prism.Gateway.Testing.ScriptedResponse.WithToolCall("lookup_order", new Dictionary<string, object?> { ["id"] = "42" }),
                Prism.Gateway.Testing.ScriptedResponse.WithText("Order 42 is on its way."))
            .WithServices(s =>
            {
                s.AddLogging(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
                s.AddSingleton<ISecretProvider>(new Provider());
                s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(artefact)).ConfigureOutbound(o => o.AllowedHosts.Add("127.0.0.1")));
            })
            .BuildAsync(ct);
        return (host, logs);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task An_agent_calls_a_planned_http_tool_and_the_credential_leaks_nowhere()
    {
        var ct = TestContext.Current.CancellationToken;
        var artefact = Agent("/echo-secret?order=");
        var (host, logs) = await HostAsync(artefact, ct);
        await using var _ = host;
        var run = await host.RunAsync(new RunRequest { Agent = artefact.Ref.Name, AgentVersion = artefact.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Where is 42?")] }, ct);

        run.Output.Should().Be("Order 42 is on its way.");
        run.ShouldHaveCalled("lookup_order");
        var toolResult = host.Model("chat").Requests[1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single();
        toolResult.Result!.ToString().Should().Contain("you sent Bearer").And.NotContain(Marker);
        var events = string.Join('\n', run.Events.Select(e => JsonSerializer.Serialize(e, e.GetType())));
        events.Should().NotContain(Marker);
        logs.Text.ToString().Should().NotContain(Marker);
    }

    [Fact]
    public async Task A_tool_marked_always_raises_an_approval()
    {
        var ct = TestContext.Current.CancellationToken;
        var artefact = Agent("/orders/", approval: "always");
        var (host, _) = await HostAsync(artefact, ct);
        await using var __ = host;
        host.Approver.Approve("lookup_order");
        var run = await host.RunAsync(new RunRequest { Agent = artefact.Ref.Name, AgentVersion = artefact.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Where is 42?")] }, ct);
        run.ShouldHaveEmitted<Prism.Agents.Events.ApprovalRequestedEvent>();
        host.Approver.Requests.Should().Contain("lookup_order");
        run.Output.Should().Be("Order 42 is on its way.");
    }

    [Fact]
    public async Task A_builtin_tool_is_made_by_prism_agents_behind_the_plans_descriptor()
    {
        var ct = TestContext.Current.CancellationToken;
        var plan = Plans.Minimal(p =>
        {
            p["model"] = new JsonObject { ["target"] = "scripted/chat" };
            p["tools"] = new JsonArray(new JsonObject
            {
                ["ref"] = "files",
                ["hash"] = "h",
                ["source"] = new JsonObject { ["kind"] = "builtin", ["settings"] = new JsonObject { ["tool"] = "file_list" } },
                ["descriptor"] = new JsonObject
                {
                    ["name"] = "list_my_files",
                    ["description"] = "Lists the files of the run.",
                    ["risk"] = "ReadOnly",
                    ["parameterSchema"] = new JsonObject { ["type"] = "object" },
                },
            });
        });
        var artefact = Plans.Artefact(plan);
        await using var host = await Prism.Agents.Testing.AgentTestHost.Create()
            .WithTenant("acme")
            .WithModel("chat", Prism.Gateway.Testing.ScriptedResponse.WithToolCall("list_my_files"), Prism.Gateway.Testing.ScriptedResponse.WithText("No files."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(artefact))))
            .BuildAsync(ct);
        var run = await host.RunAsync(new RunRequest { Agent = artefact.Ref.Name, AgentVersion = artefact.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Files?")] }, ct);
        run.ShouldHaveCalled("list_my_files");
        host.Model("chat").Requests[0].Options!.Tools!.Select(t => t.Name).Should().Equal("list_my_files");
    }
}

/// <summary>T2.3: the rest of the http binding: arrays and literals in the body, typed values in the query, answers that are not JSON.</summary>
public sealed class HttpBindingTests(StubService stub) : IClassFixture<StubService>
{
    private string Url(string path) => new Uri(stub.Address, path).ToString();

    [Fact]
    public async Task Typed_values_and_arrays_are_bound_as_they_are()
    {
        var tool = Http.Tool(new
        {
            method = "POST",
            url = Url("/orders/{id}?source=tool"),
            query = new Dictionary<string, string> { ["urgent"] = "{urgent}", ["count"] = "{count}", ["late"] = "{late}" },
            body = new object[] { "{id}", new { tags = new[] { "{tag}", "fixed" } }, 5, true },
            credentialPlacement = "query:key",
        }, risk: "StateChanging", credential: "k", parameters: new
        {
            type = "object",
            properties = new { id = new { type = "string" }, urgent = new { type = "boolean" }, late = new { type = "boolean" }, count = new { type = "number" }, tag = new { type = "string" } },
        });
        var answer = await Http.CallAsync(tool, new { id = "1", urgent = true, late = false, count = 2.5, tag = "vip" });
        var query = answer.GetProperty("query");
        query.GetProperty("source").GetString().Should().Be("tool");
        query.GetProperty("urgent").GetString().Should().Be("true");
        query.GetProperty("late").GetString().Should().Be("false");
        query.GetProperty("count").GetString().Should().Be("2.5");
        query.GetProperty("key").GetString().Should().Be("[secret]");
        var body = answer.GetProperty("body");
        body[0].GetString().Should().Be("1");
        body[1].GetProperty("tags")[0].GetString().Should().Be("vip");
        body[2].GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task A_response_path_on_a_text_answer_or_a_missing_place_gives_what_there_is()
    {
        var source = new HttpToolSource(Http.Clients);
        var text = await source.CreateAsync(Http.Tool(new { method = "GET", url = Url("/echo-secret"), responsePath = "a.b" }, parameters: new { type = "object" }), Http.Activation(), CancellationToken.None);
        (await text.InvokeAsync(new AIFunctionArguments(), CancellationToken.None))!.ToString().Should().StartWith("you sent");
        (await Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/orders/{id}"), responsePath = "data.items.9" }), new { id = "1" })).ValueKind.Should().Be(JsonValueKind.Null);
        (await Http.CallAsync(Http.Tool(new { method = "GET", url = Url("/orders/{id}"), responsePath = "id.deeper" }), new { id = "1" })).ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_test_without_test_arguments_uses_none_and_a_failure_without_a_status_reports_none()
    {
        var source = new HttpToolSource(Http.Clients);
        var outcome = await source.TestAsync(Http.Tool(new { method = "GET", url = "http://10.255.255.1/x" }, parameters: new { type = "object" }), Http.Activation(), CancellationToken.None);
        outcome.Succeeded.Should().BeFalse();
        outcome.Status.Should().BeNull();
    }

    [Fact]
    public async Task Without_a_guarded_client_the_tool_cannot_be_made() =>
        await FluentActions.Awaiting(async () => await new HttpToolSource().CreateAsync(Http.Tool(new { method = "GET", url = Url("/orders/{id}") }), Http.Activation(), CancellationToken.None))
            .Should().ThrowAsync<AgentBuildException>().WithMessage("*guarded HTTP client*");
}

/// <summary>T2.3: the redactor goes first, before the host's own, however the host registered it.</summary>
public sealed class RedactorRegistrationTests
{
    private sealed class Upper : Prism.Agents.Security.IRedactor
    {
        public string Redact(string text, Prism.Agents.Security.RedactionContext context) => text.ToUpperInvariant();
    }

    public static TheoryData<int> Registrations() => [0, 1, 2];

    [Theory]
    [MemberData(nameof(Registrations))]
    public void A_hosts_redactor_runs_after_studios(int how)
    {
        var services = new ServiceCollection();
        _ = how switch
        {
            0 => services.AddSingleton<Prism.Agents.Security.IRedactor>(new Upper()),
            1 => services.AddSingleton<Prism.Agents.Security.IRedactor>(_ => new Upper()),
            _ => services.AddSingleton<Prism.Agents.Security.IRedactor, Upper>(),
        };
        services.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader()));
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<ResolvedSecrets>().Add("api", "secret-value-1");
        var redacted = provider.GetRequiredService<Prism.Agents.Security.IRedactor>()
            .Redact("key secret-value-1", new Prism.Agents.Security.RedactionContext(Prism.Agents.Security.RedactionPurpose.Persistence, new Prism.Agents.Tenancy.TenantId("acme")));
        redacted.Should().Be("KEY [SECRET:API]");
        provider.GetServices<Prism.Agents.Security.IRedactor>().Should().ContainSingle();
    }
}

/// <summary>T2.3, runtime: the built-in tools are made by Prism-Agents' provider with the run's services.</summary>
[Trait("Category", "Runtime")]
public sealed class BuiltinToolRuntimeTests
{
    [Theory]
    [InlineData("http_fetch")]
    [InlineData("file_read")]
    [InlineData("file_write")]
    [InlineData("file_list")]
    public async Task Each_built_in_tool_is_made(string name)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await Prism.Agents.Testing.AgentTestHost.Create().WithTenant("acme").WithModel("chat").BuildAsync(ct);
        var tool = new ToolPlan("t", "h")
        {
            Source = new ToolSourcePlan("builtin") { Settings = JsonSerializer.SerializeToElement(new { tool = name, hosts = new[] { "docs.example", " " } }) },
            Descriptor = new ToolDescriptorPlan { Name = "mine", Description = "d", Risk = "ReadOnly", ParameterSchema = JsonElement.Parse("""{ "type": "object" }""") },
        };
        var activation = new ToolActivation(new WorkspaceId("acme"), host.Services) { Agent = "support--triage" };
        (await new BuiltinToolSource().CreateAsync(tool, activation, ct)).Name.Should().Be(name);
        var provider = new PlannedToolProvider(new WorkspaceId("acme"), [(tool, new BuiltinToolSource())], null);
        provider.Names.Should().Equal("mine");
        provider.Name.Should().Be(PlannedToolProvider.ProviderName);
    }

    [Fact]
    public async Task Instructions_whose_references_have_no_value_add_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var artefact = Plans.Artefact(Plans.Minimal(p =>
        {
            p["model"] = new JsonObject { ["target"] = "scripted/chat" };
            p["instructions"] = "Mind the priority {{conv.priority}}.";
        }));
        await using var host = await Prism.Agents.Testing.AgentTestHost.Create()
            .WithTenant("acme").WithModel("chat", Prism.Gateway.Testing.ScriptedResponse.WithText("Fine."))
            .WithServices(s => s.AddPrismStudioRuntime(r => r.UseArtefacts(_ => new MemoryReader(artefact))))
            .BuildAsync(ct);
        var run = await host.RunAsync(new RunRequest { Agent = artefact.Ref.Name, AgentVersion = artefact.Ref.Version, Input = [new ChatMessage(ChatRole.User, "Hi")] }, ct);
        run.Output.Should().Be("Fine.");
        host.Model("chat").Requests.Single().Messages.Select(m => m.Text).Should().NotContain(t => t.Contains("conv.priority =", StringComparison.Ordinal));
    }
}
