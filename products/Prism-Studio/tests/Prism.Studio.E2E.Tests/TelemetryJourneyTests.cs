using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>The journey both telemetry suites run (T11.4; L11, section 5): the milestone's hand-published agent with a marker string in its prompt,
/// its tool's arguments, its answer and two secrets — the model provider's credential and one a person sets — run once in a host that writes its
/// logs as JSON lines with their scopes and each finished span as a line. A context layer, and so a document, arrives with T10.</summary>
internal static class TelemetryJourney
{
    public const string Prompt = "MARK-PROMPT-7f3a", Argument = "MARK-ARG-91c2", Answer = "MARK-ANSWER-4b8e", ProviderSecret = "MARK-SECRET-55d1", StudioSecret = "MARK-SECRET-a90e";

    public static string[] Markers => [Prompt, Argument, Answer, ProviderSecret, StudioSecret];

    public sealed record Outcome(string Run, IReadOnlyList<JsonElement> Lines, string Output, JsonElement Audit);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<Outcome> RunAsync(PostgreSqlFixture postgres)
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        await using var model = await ScriptedModelServer.StartAsync();
        model.Then(new ScriptedModelServer.Turn(null, "cancel_order", $$"""{"id":"{{Argument}}"}"""), new ScriptedModelServer.Turn($"Order {Answer} is cancelled."));
        await HandPublishedAgentTests.PublishAsync(owner, HandPublishedAgentTests.Plan(model), "orders");
        var settings = HandPublishedAgentTests.Settings(connection, model, "design,apps,runtime");
        settings["Prism:Gateway:Secrets:openai-test"] = "sk-" + ProviderSecret;
        settings["Prism:Studio:Telemetry:JsonLogs"] = "true";
        settings["Prism:Studio:Telemetry:LogSpans"] = "true";
        settings["Logging:LogLevel:Prism.Studio"] = "Debug";

        string run;
        JsonElement audit;
        string output;
        await using (var host = HostProcess.Start(settings))
        {
            (await host.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, host.Output);
            await HandPublishedAgentTests.WaitForActiveAsync(host.Address);
            using var app = Client(host, HandPublishedAgentTests.AppKey);
            using var member = Client(host, HandPublishedAgentTests.MemberKey);
            var started = await app.PostAsJsonAsync(new Uri("/api/v1/workspaces/acme/apps/orders/runs", UriKind.Relative),
                new { input = new { text = $"Please cancel order {Prompt}." } }, Ct);
            var body = JsonElement.Parse(await started.Content.ReadAsStringAsync(Ct));
            started.StatusCode.Should().Be(HttpStatusCode.Accepted, body + host.Output);
            run = body.GetProperty("run").GetProperty("id").GetString()!;
            (await WaitForAsync(member, run, "waiting")).Should().Be("waiting", host.Output);

            var inbox = JsonElement.Parse(await member.GetStringAsync(new Uri("/api/v1/workspaces/acme/inbox", UriKind.Relative), Ct));
            var item = inbox.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("runId").GetString() == run);
            (await member.PostAsJsonAsync(new Uri($"/api/v1/workspaces/acme/inbox/{item.GetProperty("id").GetString()}/decision", UriKind.Relative),
                new { decision = "approve" }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, host.Output);
            (await WaitForAsync(member, run, "completed")).Should().Be("completed", host.Output);

            (await member.PutAsJsonAsync(new Uri("/api/v1/workspaces/acme/secrets/orders-api", UriKind.Relative), new { value = StudioSecret }, Ct))
                .IsSuccessStatusCode.Should().BeTrue(host.Output);
            audit = JsonElement.Parse(await member.GetStringAsync(new Uri("/api/v1/workspaces/acme/audit?limit=200", UriKind.Relative), Ct));

            // An export of the trail, run by Prism-Agents' audit store and followed to its file.
            var export = await member.PostAsJsonAsync(new Uri("/api/v1/workspaces/acme/audit:export", UriKind.Relative), new { }, Ct);
            export.StatusCode.Should().Be(HttpStatusCode.Accepted, await export.Content.ReadAsStringAsync(Ct) + host.Output);
            var operation = export.Headers.Location!;
            var state = "queued";
            for (var attempt = 0; attempt < 60 && state is "queued" or "running"; attempt++)
            {
                await Task.Delay(500, Ct);
                state = JsonElement.Parse(await member.GetStringAsync(operation, Ct)).GetProperty("state").GetString()!;
            }

            state.Should().Be("succeeded", host.Output);
            var file = await member.GetStringAsync(new Uri($"/api/v1/workspaces/acme/exports/{operation.OriginalString.Split('/')[^1]}.jsonl", UriKind.Relative), Ct);
            file.Should().Contain("studio.secret.set", "the export holds the workspace's records");

            // The follower writes the turn and ends; a moment lets the last spans and lines out before the host stops.
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
            output = host.Output;
        }

        var lines = new List<JsonElement>();
        foreach (var line in output.Split('\n'))
        {
            var text = line.Trim();
            if (text.StartsWith('{'))
            {
                try
                {
                    lines.Add(JsonElement.Parse(text));
                }
                catch (JsonException)
                {
                    // A line the console split; the search for markers reads the whole output as well.
                }
            }
        }

        return new Outcome(run, lines, output, audit);
    }

    public static string Category(JsonElement line) => line.TryGetProperty("Category", out var c) ? c.GetString() ?? string.Empty : string.Empty;

    /// <summary>The values of the line's scopes, by name.</summary>
    public static Dictionary<string, string> Scope(JsonElement line)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (line.TryGetProperty("Scopes", out var scopes) && scopes.ValueKind == JsonValueKind.Array)
        {
            foreach (var scope in scopes.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object))
            {
                foreach (var property in scope.EnumerateObject())
                {
                    values[property.Name] = property.Value.ToString();
                }
            }
        }

        return values;
    }

    /// <summary>A span line's name, source and attributes.</summary>
    public static (string Span, string Source, Dictionary<string, string?> Attributes) Span(JsonElement line)
    {
        var state = line.GetProperty("State");
        var attributes = JsonSerializer.Deserialize<Dictionary<string, string?>>(state.GetProperty("Attributes").GetString()!) ?? [];
        return (state.GetProperty("Span").GetString()!, state.GetProperty("Source").GetString()!, attributes);
    }

    private static HttpClient Client(HostProcess host, string key)
    {
        var client = new HttpClient { BaseAddress = host.Address, Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    private static async Task<string?> WaitForAsync(HttpClient client, string run, string status)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        string? now = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var response = await client.GetAsync(new Uri($"/api/v1/workspaces/acme/runs/{run}", UriKind.Relative), Ct);
            if (response.IsSuccessStatusCode)
            {
                now = JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct)).GetProperty("status").GetString();
                if (now == status)
                {
                    return now;
                }
            }

            await Task.Delay(500, Ct);
        }

        return now;
    }
}

/// <summary>T11.4, <c>TelemetryScopeTests</c> (L11, section 5): over the journey, every span of Studio's carries the workspace as the tenant, and
/// the run where there is one; every log line of Studio's written for the workspace carries it in its scope; every audit record the journey
/// wrote is in the workspace's chain, the run's with the run.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class TelemetryScopeTests(PostgreSqlFixture postgres)
{
    /// <summary>Studio's work that belongs to no workspace: the host's start and stop, system scopes, deliveries across workspaces, the hourly
    /// retention across workspaces.</summary>
    private static readonly string[] SystemCategories =
    [
        "Prism.Studio.Infrastructure.Tenancy.LoggingSystemScopeAuditor", "Prism.Studio.Host", "Prism.Studio.Runtime.StudioRuntimeValidation",
        "Prism.Studio.Stores.PostgreSql.OutboxDispatcher", "Prism.Studio.Stores.PostgreSql.AuditDeliveryService", "Prism.Studio.Stores.PostgreSql.AuditDelivery",
        "Prism.Studio.Identity.Infrastructure.BootstrapCode", "Prism.Studio.Workspaces.Retention.RetentionWork",
    ];

    [Fact]
    public async Task Every_span_log_line_and_audit_record_of_studio_carries_the_tenant_and_the_run()
    {
        var outcome = await TelemetryJourney.RunAsync(postgres);
        var spans = outcome.Lines.Where(l => TelemetryJourney.Category(l) == "Prism.Studio.Spans").Select(TelemetryJourney.Span).ToList();
        var studio = spans.Where(s => s.Source.StartsWith("Prism.Studio.", StringComparison.Ordinal)).ToList();
        studio.Should().Contain(s => s.Span == "studio.app.run", outcome.Output);
        studio.Should().Contain(s => s.Span == "studio.plane.call");
        studio.Where(s => s.Attributes.GetValueOrDefault("prism.tenant.id") != "acme").Select(s => s.Span + " " + JsonSerializer.Serialize(s.Attributes))
            .Should().BeEmpty("every span of Studio's carries the tenant");
        studio.Single(s => s.Span == "studio.app.run").Attributes["prism.run.id"].Should().Be(outcome.Run);
        studio.Where(s => s.Span == "studio.plane.call" && s.Attributes.GetValueOrDefault("prism.studio.operation") == "start_run")
            .Should().OnlyContain(s => s.Attributes.GetValueOrDefault("prism.run.id") == outcome.Run, "the run's own calls carry the run");

        var lines = outcome.Lines.Where(l => TelemetryJourney.Category(l).StartsWith("Prism.Studio.", StringComparison.Ordinal)
                && TelemetryJourney.Category(l) != "Prism.Studio.Spans" && !SystemCategories.Any(c => TelemetryJourney.Category(l).StartsWith(c, StringComparison.Ordinal)))
            .ToList();
        lines.Should().NotBeEmpty("the journey's requests and its run write lines of Studio's");
        lines.Where(l => TelemetryJourney.Scope(l).GetValueOrDefault("prism.tenant.id") != "acme").Select(l => l.ToString())
            .Should().BeEmpty("every log line of Studio's written for the workspace carries it");

        var records = outcome.Audit.GetProperty("items").EnumerateArray().ToList();
        records.Should().Contain(r => r.GetProperty("action").GetString() == "studio.secret.set");
        records.Where(r => r.TryGetProperty("run", out _)).Should().NotBeEmpty("the run's records carry the run")
            .And.OnlyContain(r => r.GetProperty("run").GetString() == outcome.Run);
    }
}

/// <summary>T11.4, <c>LogContentTests</c> (L11, section 5): over the journey, no marker of a prompt, an answer, a tool's arguments or a secret is in
/// any captured log line or span, of Studio's or of a component's.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class LogContentTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task No_prompt_answer_argument_or_secret_is_in_the_logs_or_the_spans()
    {
        var outcome = await TelemetryJourney.RunAsync(postgres);
        outcome.Lines.Should().Contain(l => TelemetryJourney.Category(l) == "Prism.Studio.Spans", "the host wrote its spans");
        foreach (var marker in TelemetryJourney.Markers)
        {
            var found = outcome.Output.Split('\n').Where(l => l.Contains(marker, StringComparison.Ordinal)).ToList();
            found.Should().BeEmpty($"{marker} is content, and no log line or span holds content");
        }
    }
}
