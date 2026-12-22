using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Tools.Http;
using PrismRag.Plugins.Tools.Web;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.E2E.Tests.Templates;

/// <summary>
/// The API host with the node types and tools the templates use, the chat model's answers scripted, and an owner who
/// makes agents from them.
/// </summary>
public sealed class TemplateHost : IAsyncLifetime
{
    private const string Email = "templates@example.com";

    private readonly PostgresFixture _server = new();
    private ApiTestHost? _host;
    private PrismRagClient? _session;

    public ScriptedCompletions Script { get; } = new() { ScriptRetrieval = true };

    public PrismRagClient Session => _session ?? throw new InvalidOperationException("The host was not started.");

    public async ValueTask InitializeAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        Script.Features.Add("agent");
        Script.Features.Add("categorize");
        await _server.InitializeAsync();
        var settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
        {
            ["PrismRag:Plugins:Load:Enabled:6"] = NodesPlugin.PluginId,
            ["PrismRag:Plugins:Load:Enabled:7"] = HttpToolsPlugin.PluginId,
            ["PrismRag:Plugins:Load:Enabled:8"] = WebToolsPlugin.PluginId,
        };
        _host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                Settings = settings,
                Plugins = [.. ScriptedCompletions.Plugins, typeof(NodesPlugin).Assembly, typeof(HttpToolsPlugin).Assembly, typeof(WebToolsPlugin).Assembly],
                Configure = Script.Configure,
            },
            cancellation);
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = _host.Address, MaxRetries = 0, Transport = _host.CreateHandler() }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: cancellation);
        }

        _session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = _host.Address, MaxRetries = 0, Transport = _host.CreateHandler() });
        await _session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellation);
        (await _session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, cancellation)).EnsureSuccessStatusCode();
        (await _session.Http.PutAsJsonAsync(new Uri("api/v1/default-models/chat", UriKind.Relative), new { model = $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}" }, cancellation)).EnsureSuccessStatusCode();
    }

    public async ValueTask DisposeAsync()
    {
        _session?.Dispose();
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _server.DisposeAsync();
    }
}

/// <summary>What a template is run with, what the scripted models answer in turn, and the final message it ends with.</summary>
/// <param name="Slug">The template.</param>
/// <param name="Query">The user's message, for a conversational or webhook agent.</param>
/// <param name="Inputs">The values of Begin's form, for a task.</param>
/// <param name="Answers">What the models answer, in the order the nodes ask.</param>
/// <param name="Reply">What a person answers when the run asks, if it asks.</param>
/// <param name="Final">The text the run's answer ends with.</param>
public sealed record TemplateCase(string Slug, string? Query, object? Inputs, IReadOnlyList<string> Answers, object? Reply, string Final)
{
    public override string ToString() => Slug;
}

/// <summary>
/// Every template the platform ships (FR-AGT-002, WP-6.17): made into an agent, its draft validated with no error in its
/// checklist, and run as a test with scripted models to the final message it is built to end with.
/// </summary>
[Trait("Category", "E2E")]
[Collection("Templates")]
public sealed class TemplateRegressionTests(TemplateHost host) : IClassFixture<TemplateHost>
{
    public static TheoryData<TemplateCase> Cases { get; } =
    [
        new TemplateCase("knowledge-qa", "How many leave days do I have?", null, ["Twenty-five days a year."], null, "Twenty-five days a year."),
        new TemplateCase("customer-support", "How do I reset my password?", null, ["product", "Open Settings and choose Reset password."], null, "Open Settings and choose Reset password."),
        new TemplateCase("research-web", "What is the boiling point of water?", null, ["It boils at 100 °C at sea level."], null, "It boils at 100 °C at sea level."),
        new TemplateCase("sql-assistant", "Table orders(id, total). Total of all orders?", null, ["SELECT SUM(total) FROM orders;"], null, "SELECT SUM(total) FROM orders;"),
        new TemplateCase("document-summariser", null, new { document = "The meeting agreed the budget.", length = "one paragraph" }, ["The budget was agreed."], null, "The budget was agreed."),
        new TemplateCase("report-generator", null, new { topic = "Remote work", audience = "Managers" }, ["Remote work report."], null, "Remote work report."),
        new TemplateCase("multi-agent-supervisor", "Rewrite this note politely: send it now", null, ["writing", "Could you send it now, please?", "Could you please send it now?"], null, "Could you please send it now?"),
        new TemplateCase("translator", null, new { text = "Good morning", language = "French" }, ["Bonjour"], null, "Bonjour"),
        new TemplateCase("form-filling", "I need some time off.", null, ["Dear manager, I request annual leave from 1 to 5 June."], new { from = "1 June", to = "5 June", kind = "annual" }, "Dear manager, I request annual leave from 1 to 5 June."),
        new TemplateCase("webhook-classifier", "The export button does nothing.", null, ["bug"], null, "bug"),
        new TemplateCase("file-iteration", "Sum them up.", null, ["There were no files to go through."], null, "There were no files to go through."),
        new TemplateCase("reflection-loop", "Why is the sky blue?", null, ["Because of Rayleigh scattering.", "GOOD"], null, "Because of Rayleigh scattering."),
    ];

    [Fact]
    public async Task Twelve_templates__or_more__are_offered()
    {
        var templates = await host.Session.Http.GetFromJsonAsync<JsonElement>(new Uri("api/v1/agents/templates", UriKind.Relative), TestContext.Current.CancellationToken);

        templates.EnumerateArray().Select(template => template.GetProperty("slug").GetString()).Should().BeEquivalentTo(Cases.Select(item => item.Data.Slug));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_template__is_made_into_an_agent__validates_clean__and_runs_to_its_final_message(TemplateCase item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var cancellation = TestContext.Current.CancellationToken;
        var http = host.Session.Http;
        host.Script.Reset();
        foreach (var answer in item.Answers)
        {
            host.Script.Answer(answer);
        }

        using var created = await http.PostAsJsonAsync(new Uri("api/v1/agents", UriKind.Relative), new { name = $"From {item.Slug}", template = item.Slug }, cancellation);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(cancellation));
        var agent = (await created.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("id").GetString()!;

        using var validated = await http.PostAsync(new Uri($"api/v1/agents/{agent}:validate", UriKind.Relative), null, cancellation);
        var checklist = await validated.Content.ReadFromJsonAsync<JsonElement>(cancellation);
        checklist.GetProperty("items").EnumerateArray().Where(issue => issue.GetProperty("severity").GetString() == "error")
            .Select(issue => $"{issue.GetProperty("nodeId")}: {issue.GetProperty("message").GetString()}")
            .Should().BeEmpty("the template {0} validates with no error", item.Slug);

        using var started = await http.PostAsJsonAsync(
            new Uri($"api/v1/agents/{agent}/runs", UriKind.Relative),
            new { query = item.Query, inputs = item.Inputs, mode = "test", stream = false },
            cancellation);
        started.StatusCode.Should().Be(HttpStatusCode.OK, await started.Content.ReadAsStringAsync(cancellation));
        var run = await started.Content.ReadFromJsonAsync<JsonElement>(cancellation);
        var runId = run.GetProperty("id").GetString()!;
        if (item.Reply is not null)
        {
            run.GetProperty("status").GetString().Should().Be("suspended", run.ToString());
            var requestId = await PendingRequestAsync(http, agent, runId, cancellation);
            using var replied = await http.PostAsJsonAsync(new Uri($"api/v1/agents/{agent}/runs/{runId}/responses", UriKind.Relative), new { requestId, payload = item.Reply }, cancellation);
            replied.StatusCode.Should().Be(HttpStatusCode.OK, await replied.Content.ReadAsStringAsync(cancellation));
            await replied.Content.ReadAsStringAsync(cancellation);
        }

        var ended = default(JsonElement);
        await Eventually.BecomesTrueAsync(
            async () =>
            {
                ended = await http.GetFromJsonAsync<JsonElement>(new Uri($"api/v1/agents/{agent}/runs/{runId}", UriKind.Relative), cancellation);
                return ended.GetProperty("status").GetString() is "succeeded" or "failed" or "cancelled";
            },
            "the run ends",
            TimeSpan.FromSeconds(60),
            cancellation);
        ended.GetProperty("status").GetString().Should().Be("succeeded", ended.ToString());
        ended.GetProperty("content").GetString().Should().EndWith(item.Final, "the template {0} ends with its final message", item.Slug);
    }

    // The request a suspended run waits on, from its events.
    private static async Task<string> PendingRequestAsync(HttpClient http, string agent, string run, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"api/v1/agents/{agent}/runs/{run}/events", UriKind.Relative));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellation));
        while (await reader.ReadLineAsync(cancellation) is { } line)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal) && line.Contains("input.requested", StringComparison.Ordinal))
            {
                using var document = JsonDocument.Parse(line["data: ".Length..]);
                return document.RootElement.GetProperty("data").GetProperty("requestId").GetString()!;
            }
        }

        throw new InvalidOperationException("The run asked nothing.");
    }
}
