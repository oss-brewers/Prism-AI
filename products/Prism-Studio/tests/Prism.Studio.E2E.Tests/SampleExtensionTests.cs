using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Prism.Studio.Extensions;
using Prism.Studio.Extensions.Testing;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Samples.Extension;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T12.2 (STU-EXT-1, STU-EXT-2, STU-EXT-4): the sample extension under <c>samples/</c>, loaded by a host from the path of its file in
/// <c>Prism:Studio:Plugins</c>. Its node type is in the palette of a flow with its package as the provider, its tool source's ready-made tool is in
/// the workspace's catalogue and its guardrail among the guardrails a workspace chooses from; a flow that uses its node type is published and runs to
/// its end. Its kits are the classes below.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class SampleExtensionTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Flow() => new
    {
        schemaVersion = "2.0",
        kind = "flow",
        variables = new { conversation = Array.Empty<object>(), environment = Array.Empty<object>() },
        nodes = new object[]
        {
            new { id = "begin", type = "begin", config = new { mode = "task" } },
            new { id = "count", type = WordCountNodeFactory.Type, config = new { text = "{{sys.query}}" } },
            new { id = "say", type = "message", config = new { text = "{{count.words}} words; the longest is {{count.longest}}." } },
        },
        edges = new object[] { new { from = "begin", to = "count" }, new { from = "count", to = "say" } },
        layout = new { },
    };

    [Fact]
    public async Task The_sample_is_in_the_palette_and_the_catalogue_and_a_flow_that_uses_it_runs()
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        await WorkspaceAsync(owner);
        await using var model = await ScriptedModelServer.StartAsync();
        var settings = HandPublishedAgentTests.Settings(connection, model, "all");
        settings["Prism:Studio:Plugins:0"] = typeof(SamplePlugin).Assembly.Location;
        await using var host = HostProcess.Start(settings);
        (await host.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, host.Output);
        using var client = new HttpClient { BaseAddress = host.Address, Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", HandPublishedAgentTests.MemberKey);

        // The palette: the node type, with the package as its provider.
        var nodes = await GetAsync(client, "catalog/nodes?kind=flow", host);
        var described = nodes.GetProperty("nodes").EnumerateArray().Single(n => n.GetProperty("typeId").GetString() == WordCountNodeFactory.Type);
        described.GetProperty("provider").GetString().Should().Be(SamplePlugin.PackageId);

        // The catalogue: the tool source's ready-made tool, and the guardrail.
        var tools = await GetAsync(client, "tools", host);
        Items(tools).Select(t => t.GetProperty("slug").GetString()).Should().Contain("sample-reverse", tools.ToString());
        var guardrails = await GetAsync(client, "guardrails/types", host);
        guardrails.ToString().Should().Contain("sample.no-shouting");

        // A flow that uses the node type: validated, published, set live in an API app, and run to its end.
        await SendAsync(client, HttpMethod.Post, "solutions", new { slug = "words", name = "Words" }, HttpStatusCode.Created, host);
        await SendAsync(client, HttpMethod.Post, "solutions/words/designs", new { slug = "counter", name = "Counter", kind = "flow" }, HttpStatusCode.Created, host);
        const string design = "solutions/words/designs/counter";
        var empty = await GetAsync(client, $"{design}/draft", host);
        var saved = await SendAsync(client, HttpMethod.Put, $"{design}/draft", new { baseHash = empty.GetProperty("documentHash").GetString(), document = Flow() }, HttpStatusCode.OK, host);
        var hash = saved.GetProperty("documentHash").GetString()!;
        var checklist = await SendAsync(client, HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash }, HttpStatusCode.OK, host);
        checklist.GetProperty("counts").GetProperty("error").GetInt32().Should().Be(0, checklist.ToString());
        var published = await SendAsync(client, HttpMethod.Post, $"{design}:publish", new { draftHash = hash }, HttpStatusCode.Created, host);
        await SendAsync(client, HttpMethod.Post, "apps", new { slug = "counter", name = "Counter", kind = "api", design = "words/counter" }, HttpStatusCode.Created, host);
        await SendAsync(client, HttpMethod.Put, "apps/counter/live", new { version = published.GetProperty("version").GetProperty("number").GetInt32(), reason = "First." }, HttpStatusCode.OK, host);

        var started = await SendAsync(client, HttpMethod.Post, "apps/counter/runs", new { input = new { text = "count these extraordinary words" } }, HttpStatusCode.Accepted, host);
        var run = started.GetProperty("run").GetProperty("id").GetString()!;
        var done = await WaitForRunAsync(client, run);
        done.GetProperty("status").GetString().Should().Be("completed", done + host.Output[^Math.Min(host.Output.Length, 6000)..]);
        var trace = await GetAsync(client, $"runs/{run}/trace", host);
        // The count node's outputs, in the trace's summary of the step: four words, the longest "extraordinary".
        trace.GetRawText().Should().MatchRegex("words[^0-9a-z]{1,12}4", trace.GetRawText()).And.MatchRegex("longest[^a-z]{1,12}extraordinary");
    }

    /// <summary>The workspace acme, active, as the saga leaves a new one.</summary>
    internal static async Task WorkspaceAsync(string owner)
    {
        await using var db = new Npgsql.NpgsqlConnection(owner);
        await db.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(
            "INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now()) ON CONFLICT (id) DO NOTHING", db);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // A list, or a page's items.
    private static IEnumerable<JsonElement> Items(JsonElement json) =>
        json.ValueKind == JsonValueKind.Array ? json.EnumerateArray() : json.EnumerateObject().First(p => p.Value.ValueKind == JsonValueKind.Array).Value.EnumerateArray();

    private static async Task<JsonElement> GetAsync(HttpClient client, string path, HostProcess host) => await SendAsync(client, HttpMethod.Get, path, null, HttpStatusCode.OK, host);

    private static async Task<JsonElement> SendAsync(HttpClient client, HttpMethod method, string path, object? body, HttpStatusCode expected, HostProcess host)
    {
        using var request = new HttpRequestMessage(method, new Uri("/api/v1/workspaces/acme/" + path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(expected, $"{method} {path}: {text}\n{host.Output[^Math.Min(host.Output.Length, 4000)..]}");
        return text.Length > 0 && text[0] is '{' or '[' ? JsonElement.Parse(text) : default;
    }

    private static async Task<JsonElement> WaitForRunAsync(HttpClient client, string run)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        JsonElement body = default;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var response = await client.GetAsync(new Uri($"/api/v1/workspaces/acme/runs/{run}", UriKind.Relative), Ct);
            body = JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct));
            if (response.IsSuccessStatusCode && body.GetProperty("status").GetString() is "completed" or "failed")
            {
                return body;
            }

            await Task.Delay(500, Ct);
        }

        return body;
    }
}

// The sample's kits: TCK-NODE, TCK-TOOLSOURCE and TCK-GUARDRAIL, as a third party's tests derive from the published kit.

public sealed class SampleWordCount : NodeTypeFixture
{
    public override IWorkflowNodeFactory Factory { get; } = new WordCountNodeFactory();

    public override JsonElement ValidConfig { get; } = JsonElement.Parse("""{"text":"Count the words of {{sys.query}}"}""");
}

public sealed class SampleReverse : ToolSourceFixture
{
    public override IToolSource Source { get; } = new ReverseToolSource();

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("{}");
}

public sealed class SampleNoShouting : GuardrailFixture
{
    public override IGuardrailFactory Factory { get; } = new NoShoutingGuardrailFactory();

    public override JsonElement ValidSettings { get; } = JsonElement.Parse("""{"minLetters":8}""");
}

public sealed class SampleWordCountConformance(SampleWordCount fixture) : NodeTypeConformanceTests<SampleWordCount>(fixture), IClassFixture<SampleWordCount>;

public sealed class SampleReverseConformance(SampleReverse fixture) : ToolSourceConformanceTests<SampleReverse>(fixture), IClassFixture<SampleReverse>;

public sealed class SampleNoShoutingConformance(SampleNoShouting fixture) : GuardrailConformanceTests<SampleNoShouting>(fixture), IClassFixture<SampleNoShouting>;

/// <summary>What the sample's parts do, beyond their kits.</summary>
public sealed class SampleExtensionUnitTests
{
    [Fact]
    public async Task The_plugin_registers_its_three_parts_and_each_does_what_it_says()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        var plugin = new SamplePlugin();
        plugin.Register(new StudioPluginBuilder(services));

        plugin.Id.Should().Be("prism-studio-sample");
        services.Select(d => d.ServiceType).Should().Contain([typeof(IWorkflowNodeFactory), typeof(Prism.Studio.Nodes.INodeDescriptorSource), typeof(IToolSource), typeof(IGuardrailFactory)]);
        WordCountNodeFactory.Words("  two   words ").Should().Equal("two", "words");
        ReverseToolSource.Reversed("abc").Should().Be("cba");
        NoShoutingGuardrailFactory.Shouts("PLEASE HELP ME NOW", 8).Should().BeTrue();
        NoShoutingGuardrailFactory.Shouts("Please help me now", 8).Should().BeFalse();
        var source = new ReverseToolSource();
        var function = await source.CreateAsync(new SampleReverse().Plan(JsonElement.Parse("{}")) with { Descriptor = source.BuiltIns[0].Descriptor }, new SampleReverse().Activation(), CancellationToken.None);
        (await function.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments(new Dictionary<string, object?> { ["text"] = "Prism" }), CancellationToken.None))!.ToString().Should().Be("msirP");
        var guardrail = (Prism.Agents.Guardrails.IInputGuardrail)new NoShoutingGuardrailFactory().Create(default, new GuardrailActivation(new WorkspaceId("sample"), new SampleReverse().Services));
        var verdict = await guardrail.CheckAsync(new Prism.Agents.Guardrails.InputGuardrailContext(new Prism.Agents.Tenancy.TenantId("sample"), new Prism.Agents.RunId("r"), "agent",
            [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "STOP SHOUTING AT ME")], null), CancellationToken.None);
        verdict.Should().BeOfType<Prism.Agents.Guardrails.GuardrailVerdict.Block>();
        guardrail.Id.Should().Be("sample.no-shouting");
    }
}
