using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using PrismRag.Abstractions.Hosting;
using PrismRag.Client;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Connectors.Web;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using static PrismRag.E2E.Tests.Journeys.JourneySupport;

namespace PrismRag.E2E.Tests.Journeys;

/// <summary>
/// Journey J8 (product document 04) on the context layer: Sam, the security reviewer and the deployment's platform
/// administrator, proves isolation. The deployment is the API host on PostgreSQL with the real ingestion, retrieval,
/// Prism Gateway and audit trail (to the host's audit sink), its spans, log records and metrics captured as an exporter
/// receives them; the answer model is the scripted provider's echoing model, through the host's <c>echo</c> connection, so
/// the answer holds the question and the document's words.
/// <list type="number">
/// <item>The role matrix the authoriser enforces (L09, section 3, as built: the tenant roles owner, admin, editor and
/// viewer, with sharing, ownership and grants) is tried through the API as each role of a team, and each cell's answer is
/// the matrix's. Sharing changes (a dataset's sharing scope, a grant given and taken back) reach the audit sink with the
/// team as their tenant.</item>
/// <item>A generated sample of the isolation suite: every route of the deployment that names a resource of the kinds a
/// second team's owner made (the tenant, a dataset and its document, a memory, a data source, a webhook subscription),
/// called by a member of the first team with her token and with a key of her tenant that holds every scope, answers 404
/// or 403 and nothing of the second team (RAG-SEC). The whole suite, with a seeder for every tenant-owned entity, is
/// <c>IsolationSuiteTests</c>.</item>
/// <item>No document text, question or answer is in the spans, log records or metrics of an ingestion and an answer; the
/// secrets given to the deployment (a data source's credential, a webhook's signing secret, an API key) are in no answer
/// after the one that shows them once, no log record, no span and no audit record.</item>
/// </list>
/// </summary>
[Trait("Category", "E2E")]
public sealed partial class JourneyJ8Tests : IAsyncLifetime
{
    private const string Sam = "sam@example.com";

    // Words that appear nowhere but in what the test sends: the document's text and the question, which the echoing
    // model answers with.
    private const string DocumentText = "The quartermaster's ledger lists seventeen brass lanterns and a vermilion hammock.";
    private const string Question = "What colour is the quartermaster's hammock?";

    private static readonly string[] _content = ["quartermaster", "lanterns", "vermilion", "hammock"];

    private readonly PostgresFixture _server = new();
    private readonly ConcurrentQueue<Activity> _spans = new();
    private readonly ConcurrentQueue<string> _logs = new();
    private readonly MetricRecorder _metrics = new(TelemetryCatalog.Meters);
    private readonly RecordingAuditSink _audit = new();
    private ApiTestHost? _host;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ApiTestHost Host => _host!;

    public async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
                {
                    ["Prism:Rag:Host:Roles"] = "ingestion",
                    ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "2",
                    ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
                    ["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                    ["Prism:Rag:Plugins:Load:Enabled:9"] = RestApiPlugin.PluginId,
                    ["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                    ["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                },
                Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly, typeof(RestApiPlugin).Assembly],

                // What the exporters receive: every span that ended and every log record, after Prism-RAG's processors;
                // and what the audit sink receives.
                Configure = builder =>
                {
                    builder.Services.AddSingleton<IKnowledgeAuditSink>(_audit);
                    builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(new SpanCollector(_spans)));
                    builder.Services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddProcessor(new LogCollector(_logs)));
                },
            },
            Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _server.DisposeAsync();
        _metrics.Dispose();
    }

    [Fact]
    public async Task Sam_reviews_the_role_matrix_and_the_audit_trail__runs_the_isolation_suite__and_finds_no_content_or_secret_leaked()
    {
        using var sam = await ClientAsync(Sam, "Sam", bootstrap: true);
        using var olga = await ClientAsync("olga@example.com", "Olga");
        var team = Host.Identities.CreateTenant(Host.Identities["olga@example.com"]);
        olga.Workspace = team;
        var members = new Dictionary<string, PrismRagClient>(StringComparer.Ordinal) { ["owner"] = olga };
        foreach (var role in new[] { "admin", "editor", "viewer" })
        {
            members[role] = await MemberAsync(olga, team, $"{role}@example.com", role);
        }

        // Step 1: the role matrix is the enforced one.
        var probes = Probes();
        Matrix.Keys.Should().BeEquivalentTo(probes.Keys, "the journey tries every row of the matrix, and no other");
        var mismatches = new List<string>();
        foreach (var (row, cells) in Matrix)
        {
            foreach (var (role, cell) in cells)
            {
                var observed = await probes[row](members, role);
                if (observed != cell)
                {
                    mismatches.Add($"'{row}' as {role}: the matrix says '{cell}', the deployment does '{observed}'");
                }
            }
        }

        mismatches.Should().BeEmpty();

        // Step 1: the sharing changes of the team reach the audit sink, with the team as their tenant.
        var viewerId = (await OkAsync(members["viewer"], HttpMethod.Get, "rag/v1/whoami")).GetProperty("subject").GetString()!;
        var audited = (await OkAsync(olga, HttpMethod.Post, "rag/v1/datasets", new { name = "Audited", sharingScope = "workspace" })).GetProperty("id").GetString()!;
        var (changed, _) = await PatchAsync(olga, $"rag/v1/datasets/{audited}", new { sharingScope = "private" });
        changed.Should().Be(HttpStatusCode.OK);
        var grant = (await OkAsync(olga, HttpMethod.Post, $"rag/v1/datasets/{audited}/grants", new { principalKind = "user", principalId = viewerId, role = "editor" })).GetProperty("id").GetString()!;
        await OkAsync(olga, HttpMethod.Delete, $"rag/v1/datasets/{audited}/grants/{grant}");
        var sharing = await _audit.WaitForAsync(record => record.Action == "dataset.sharing_change" && record.TargetId == audited, cancellationToken: Cancellation);
        await _audit.WaitForAsync(record => record.Action == "resource.grant" && record.TargetId == audited, cancellationToken: Cancellation);
        await _audit.WaitForAsync(record => record.Action == "resource.revoke_grant" && record.TargetId == audited, cancellationToken: Cancellation);
        sharing.Outcome.Should().Be(KnowledgeAuditRecord.Success);
        sharing.Tenant.Should().NotBeNull();
        sharing.Tenant!.Value.ToString().Should().Be(team, "the record names the team as its tenant");
        _audit.Records.Where(record => record.TargetId == audited).Should().OnlyContain(record => record.Tenant != null && record.Tenant.Value.ToString() == team);

        // Step 2: the isolation suite, a generated sample of it, reports no access across tenants.
        var (called, leaks) = await IsolationSampleAsync(members["editor"], team);
        called.Should().BeGreaterThan(100, "the sample covers the routes of every seeded kind");
        leaks.Should().BeEmpty(string.Join('\n', leaks));

        // Step 3: an ingestion and an answer, then no content in the telemetry and no secret anywhere.
        var sourceSecret = $"ds-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}";
        await OkAsync(olga, HttpMethod.Post, "rag/v1/data-sources", new { name = "Ledger API", connectorId = "rest", settings = SourceSettings("https://ledger.example.com/"), credential = new { method = "api_key", secret = sourceSecret } });
        var hookSecret = (await OkAsync(olga, HttpMethod.Post, "rag/v1/webhook-subscriptions", new { name = "Ledger hooks", address = "https://hooks.example.com/prismrag", events = new[] { "document.ingested" } })).GetProperty("secret").GetString()!;
        var apiKey = (await OkAsync(olga, HttpMethod.Post, "rag/v1/api-keys", new { name = "Ledger", scopes = new[] { "datasets:read" } })).GetProperty("secret").GetString()!;
        var dataset = (await OkAsync(olga, HttpMethod.Post, "rag/v1/datasets", new { name = "Ledger" })).GetProperty("id").GetString()!;
        await UploadAsync(olga, dataset, ("ledger.txt", DocumentText));
        await IngestedAsync(olga, dataset, 1);
        using (var asked = await olga.Http.PostAsJsonAsync(new Uri("rag/v1/answers", UriKind.Relative), new { question = Question, datasets = new[] { dataset }, stream = true, answer = new { model = $"echo/{ScriptedModelProvider.ChatModel}" } }, Cancellation))
        {
            var stream = await asked.Content.ReadAsStringAsync(Cancellation);
            asked.StatusCode.Should().Be(HttpStatusCode.OK, stream);
            var answer = Events(stream).Single(found => found.Name == "answer.completed").Data.GetProperty("text").GetString();
            answer.Should().Contain("hammock", "the echoing model answers with the prompt, so the answer holds the content");
        }

        await Eventually.BecomesTrueAsync(() => _spans.Any(span => TextOf(span).Contains("answers", StringComparison.Ordinal)), "the answer's span has ended", TimeSpan.FromSeconds(30), Cancellation);
        _metrics.Observe();
        var secrets = new[] { sourceSecret, hookSecret, apiKey };
        var spans = _spans.Select(TextOf).ToList();
        Leaks(spans, _content).Should().BeEmpty("no span holds content");
        Leaks(_logs, _content).Should().BeEmpty("no log record holds content");
        Leaks(_metrics.Texts, _content).Should().BeEmpty("no metric holds content");
        spans.Should().Contain(span => span.Contains("answers", StringComparison.Ordinal), "the answer was traced").And.HaveCountGreaterThan(10);
        Leaks(spans, secrets).Should().BeEmpty("no span holds a secret");
        Leaks(_logs, secrets).Should().BeEmpty("no log record holds a secret");

        // Not in the answers that show the resources again, nor in the audit trail.
        List<string> reads =
        [
            (await OkAsync(olga, HttpMethod.Get, "rag/v1/data-sources")).ToString(),
            (await OkAsync(olga, HttpMethod.Get, "rag/v1/webhook-subscriptions")).ToString(),
            (await OkAsync(olga, HttpMethod.Get, "rag/v1/api-keys")).ToString(),
            JsonSerializer.Serialize(_audit.Records),
        ];
        Leaks(reads, secrets).Should().BeEmpty("no answer after the first and no audit record holds a secret");
        foreach (var member in members.Values.Where(member => !ReferenceEquals(member, olga)))
        {
            member.Dispose();
        }
    }

    // The role matrix the authoriser enforces (L09, section 3, as built), for what a tenant of the context layer holds: each
    // row, and each role's cell (✔, —, or "own only"). The rows of the platform's matrix about members, model providers,
    // usage and the workspace itself left with the accounts and the models (C2.3, C3.4).
    private static Dictionary<string, Dictionary<string, string>> Matrix { get; } = new(StringComparer.Ordinal)
    {
        ["Read shared datasets"] = Cells("✔", "✔", "✔", "✔"),
        ["Create datasets; upload, parse, edit and delete documents and chunks in shared datasets"] = Cells("✔", "✔", "✔", "—"),
        ["Edit the configuration of shared datasets"] = Cells("✔", "✔", "✔", "—"),
        ["Delete a shared dataset; change its sharing scope"] = Cells("✔", "✔", "own only", "—"),
        ["Manage data sources and webhooks"] = Cells("✔", "✔", "—", "—"),
    };

    private static Dictionary<string, string> Cells(string owner, string admin, string editor, string viewer) =>
        new(StringComparer.Ordinal) { ["owner"] = owner, ["admin"] = admin, ["editor"] = editor, ["viewer"] = viewer };

    // The REST connector's settings for a source at the address given.
    private static object SourceSettings(string address) => new
    {
        listUrl = $"{address}api/items",
        itemsPath = "items",
        idField = "id",
        updatedField = "updated",
        titleField = "title",
        contentField = "body",
        itemUrl = $"{address}items/{{id}}",
        apiKeyHeader = "X-Api-Key",
    };

    // For each row of the matrix, the call that tries it as a role, and what the deployment then allows: ✔, — or "own only".
    private static Dictionary<string, Func<Dictionary<string, PrismRagClient>, string, Task<string>>> Probes()
    {
        string? shared = null;
        async Task<string> SharedAsync(Dictionary<string, PrismRagClient> members) =>
            shared ??= (await OkAsync(members["owner"], HttpMethod.Post, "rag/v1/datasets", new { name = "Shared manual", sharingScope = "workspace" })).GetProperty("id").GetString()!;
        async Task<string> NewDatasetAsync(PrismRagClient creator) =>
            (await OkAsync(creator, HttpMethod.Post, "rag/v1/datasets", new { name = $"Shared {Unique()}", sharingScope = "workspace" })).GetProperty("id").GetString()!;

        return new(StringComparer.Ordinal)
        {
            ["Read shared datasets"] = async (members, role) =>
                Cell(await SendAsync(members[role], HttpMethod.Get, $"rag/v1/datasets/{await SharedAsync(members)}")),
            ["Create datasets; upload, parse, edit and delete documents and chunks in shared datasets"] = async (members, role) =>
                Cell(await SendAsync(members[role], HttpMethod.Post, "rag/v1/datasets", new { name = $"Created by the {role} {Unique()}" })),
            ["Edit the configuration of shared datasets"] = async (members, role) =>
                Cell(await PatchAsync(members[role], $"rag/v1/datasets/{await SharedAsync(members)}", new { description = $"Edited by the {role}" })),
            ["Delete a shared dataset; change its sharing scope"] = async (members, role) =>
            {
                // Another's shared dataset, then one of the role's own.
                var others = Cell(await SendAsync(members[role], HttpMethod.Delete, $"rag/v1/datasets/{await NewDatasetAsync(members[role == "owner" ? "admin" : "owner"])}"));
                if (others == "✔" || role == "viewer")
                {
                    return others;
                }

                return Cell(await SendAsync(members[role], HttpMethod.Delete, $"rag/v1/datasets/{await NewDatasetAsync(members[role])}")) == "✔" ? "own only" : others;
            },
            ["Manage data sources and webhooks"] = async (members, role) =>
                Cell(await SendAsync(members[role], HttpMethod.Post, "rag/v1/webhook-subscriptions", new { name = $"by-{role}-{Unique()}", address = "https://hooks.example.com/matrix", events = new[] { "document.failed" } })),
        };
    }

    // A change of a configuration, as a client makes it: the resource read, and its entity tag sent back in If-Match.
    private static async Task<(HttpStatusCode Status, JsonElement Body)> PatchAsync(PrismRagClient client, string path, object body)
    {
        using var read = await client.Http.GetAsync(new Uri(path, UriKind.Relative), Cancellation);
        using var request = new HttpRequestMessage(HttpMethod.Patch, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
        if (read.Headers.ETag is { } tag)
        {
            request.Headers.IfMatch.Add(tag);
        }

        using var response = await client.Http.SendAsync(request, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        return (response.StatusCode, text.Length == 0 ? default : JsonElement.Parse(text).Clone());
    }

    private static string Cell((HttpStatusCode Status, JsonElement Body) answer) =>
        (int)answer.Status is >= 200 and < 300 ? "✔"
        : answer.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound ? "—"
        : $"{(int)answer.Status} {answer.Body}";

    private static string Unique() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));

    // A second team, Bravo, with a resource of each kind; every route that names one of them, called by a member of Alpha
    // with her token and with a key of hers that holds every scope. Answers how many calls were made, and what leaked.
    private async Task<(int Called, List<string> Leaks)> IsolationSampleAsync(PrismRagClient alphaMember, string alpha)
    {
        using var bob = await ClientAsync("bob@example.com", "Bob");
        var bravoName = $"Bravo-{Unique()}";
        var bravo = Host.Identities.CreateTenant(Host.Identities["bob@example.com"]);
        bob.Workspace = bravo;
        var secrets = new List<string> { bravoName, "bob@example.com" };
        string Secret(string stem)
        {
            var value = $"{stem}-{Unique()}";
            secrets.Add(value);
            return value;
        }

        var ids = new Dictionary<string, string>(StringComparer.Ordinal) { ["tenant"] = bravo };
        var datasetName = Secret("dataset");
        ids["datasetId"] = (await OkAsync(bob, HttpMethod.Post, "rag/v1/datasets", new { name = datasetName, sharingScope = "workspace" })).GetProperty("id").GetString()!;
        var document = $"{Secret("document")}.txt";
        await UploadAsync(bob, ids["datasetId"], (document, "Bravo's own text."));
        await IngestedAsync(bob, ids["datasetId"], 1);
        ids["documentId"] = (await OkAsync(bob, HttpMethod.Get, $"rag/v1/datasets/{ids["datasetId"]}/documents")).GetProperty("items")[0].GetProperty("id").GetString()!;
        ids["memoryId"] = (await OkAsync(bob, HttpMethod.Post, "rag/v1/memories", new { name = Secret("memory") })).GetProperty("id").GetString()!;
        ids["dataSourceId"] = (await OkAsync(bob, HttpMethod.Post, "rag/v1/data-sources", new { name = Secret("source"), connectorId = "rest", settings = SourceSettings("https://bravo.example.com/"), credential = new { method = "api_key", secret = Secret("credential") } })).GetProperty("id").GetString()!;
        ids["subscriptionId"] = (await OkAsync(bob, HttpMethod.Post, "rag/v1/webhook-subscriptions", new { name = Secret("hooks"), address = "https://hooks.example.com/bravo", events = new[] { "document.failed" } })).GetProperty("subscription").GetProperty("id").GetString()!;

        var key = (await OkAsync(alphaMember, HttpMethod.Post, "rag/v1/api-keys", new { name = "Every scope", scopes = new[] { "datasets:read", "datasets:write", "agents:run", "admin" } })).GetProperty("secret").GetString()!;
        using var keyed = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, ApiKey = key, Transport = Host.CreateHandler(), MaxRetries = 0 });
        alphaMember.Workspace.Should().Be(alpha);

        var routes = Host.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => (Pattern: "/" + endpoint.RoutePattern.RawText!.TrimStart('/'), Methods: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []))
            .Where(route => RouteValue().Matches(route.Pattern).Any(match => ids.ContainsKey(match.Groups["name"].Value)))
            .ToList();
        var leaks = new List<string>();
        var called = 0;
        foreach (var (caller, name) in new[] { (alphaMember, "Alpha's editor"), (keyed, "a key of Alpha") })
        {
            foreach (var (pattern, methods) in routes)
            {
                foreach (var method in methods)
                {
                    var path = RouteValue().Replace(pattern, match => ids.TryGetValue(match.Groups["name"].Value, out var id) ? id : "x").TrimStart('/');
                    // A request that changes something carries an empty JSON object, so that it is refused for what it names, not for its form.
                    using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative))
                    {
                        Content = method is "POST" or "PUT" or "PATCH" ? JsonContent.Create(new { }) : null,
                    };
                    using var response = await caller.Http.SendAsync(request, Cancellation);
                    var body = await response.Content.ReadAsStringAsync(Cancellation);
                    called++;
                    var refused = response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden;
                    if (!refused)
                    {
                        leaks.Add($"{method} {pattern} as {name}: answered {(int)response.StatusCode}");
                    }

                    leaks.AddRange(secrets.Where(secret => body.Contains(secret, StringComparison.OrdinalIgnoreCase)).Select(secret => $"{method} {pattern} as {name}: the answer holds '{secret}'"));
                }
            }
        }

        (await OkAsync(bob, HttpMethod.Get, $"rag/v1/datasets/{ids["datasetId"]}")).GetProperty("name").GetString().Should().Be(datasetName, "the calls changed nothing of Bravo");
        return (called, leaks);
    }

    private Task<PrismRagClient> ClientAsync(string email, string name, bool bootstrap = false)
    {
        _ = name;
        var user = Host.Identities.Register(email, platformAdmin: bootstrap);
        return Task.FromResult(PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.Identities.Handler(user, Host.CreateHandler()), MaxRetries = 0 }));
    }

    // A user of the identity provider with the role in the team, acting in it.
    private async Task<PrismRagClient> MemberAsync(PrismRagClient owner, string team, string email, string role)
    {
        _ = owner;
        var member = await ClientAsync(email, role);
        Host.Identities.Join(Host.Identities[email], team, role);
        member.Workspace = team;
        return member;
    }

    private static List<string> Leaks(IEnumerable<string> texts, IReadOnlyList<string> forbidden) =>
        [.. texts.SelectMany(text => forbidden.Where(word => text.Contains(word, StringComparison.OrdinalIgnoreCase)).Select(word => $"'{Shorten(word)}' in: {Shorten(text)}"))];

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300] + "…";

    // Everything a span says: its name, attributes, status and events.
    private static string TextOf(Activity span)
    {
        var text = new StringBuilder().Append(span.DisplayName).Append('\n').Append(span.StatusDescription).Append('\n');
        foreach (var tag in span.TagObjects)
        {
            text.Append(tag.Key).Append('=').Append(tag.Value).Append('\n');
        }

        foreach (var spanEvent in span.Events)
        {
            text.Append(spanEvent.Name).Append('\n');
            foreach (var tag in spanEvent.Tags)
            {
                text.Append(tag.Key).Append('=').Append(tag.Value).Append('\n');
            }
        }

        return text.ToString();
    }

    [GeneratedRegex(@"\{\*{0,2}(?<name>\w+)(:[^}]*)?\}")]
    private static partial Regex RouteValue();

    private sealed class SpanCollector(ConcurrentQueue<Activity> spans) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => spans.Enqueue(data);
    }

    private sealed class LogCollector(ConcurrentQueue<string> logs) : BaseProcessor<LogRecord>
    {
        public override void OnEnd(LogRecord data)
        {
            var attributes = string.Join('\n', (data.Attributes ?? []).Select(attribute => $"{attribute.Key}={attribute.Value}"));
            logs.Enqueue($"{data.CategoryName}\n{data.FormattedMessage ?? data.Body}\n{attributes}\n{data.Exception}");
        }
    }

    /// <summary>Listens to the meters of the catalogue from before the host starts: each measurement's instrument, value and attributes.</summary>
    private sealed class MetricRecorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<string> _measured = new();

        public MetricRecorder(IReadOnlyCollection<string> meters)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (meters.Contains(instrument.Meter.Name))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
            _listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Record(instrument, value, tags));
            _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
            _listener.Start();
        }

        public IEnumerable<string> Texts => _measured;

        public void Observe() => _listener.RecordObservableInstruments();

        public void Dispose() => _listener.Dispose();

        private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var text = new StringBuilder(instrument.Name).Append(' ').Append(value);
            foreach (var tag in tags)
            {
                text.Append(' ').Append(tag.Key).Append('=').Append(tag.Value);
            }

            _measured.Enqueue(text.ToString());
        }
    }
}
