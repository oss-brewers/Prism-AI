using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using static PrismRag.E2E.Tests.Journeys.JourneySupport;

namespace PrismRag.E2E.Tests.Journeys;

/// <summary>
/// Journey J8 (product document 04): Sam, the security reviewer and the deployment's platform administrator, proves
/// isolation. The deployment is the API host on PostgreSQL with the real ingestion, retrieval, gateway and audit log, its
/// spans, log records and metrics captured as an exporter receives them; the chat model is the scripted provider's
/// echoing model, so the answer holds the question and the document's words.
/// <list type="number">
/// <item>The permission matrix of product document 02, section 1.1, read from the document, is the one enforced: each of
/// its rows is tried through the API as an owner, an admin, an editor and a viewer of a team, and each cell's answer is the
/// one the document gives (FR-ID-012). Sharing changes (a dataset's sharing scope, a grant given and taken back) are in
/// the audit log, its viewer filtered to the team and its export, and the log's chain verifies (FR-ID-040, FR-ADM-008).</item>
/// <item>A generated sample of the isolation suite: every route of the deployment that names a resource of the kinds a
/// second team's owner made (the workspace, a dataset and its document, an assistant and a conversation, an agent, a
/// model provider instance, a webhook subscription, a tool credential), called by a member of the first team with her
/// session and with a key of her workspace that holds every scope, answers 404 or 403 (401 on the public routes, which
/// take an embed token alone) and nothing of the second team (NFR-SEC-001). The whole suite, with a seeder for every workspace-owned entity, is <c>IsolationSuiteTests</c>.</item>
/// <item>No document text, question or answer is in the spans, log records or metrics of an ingestion and a chat
/// (NFR-PRIV-002); the secrets given to the deployment (a model provider's key, a tool credential, a webhook's signing
/// secret, an API key) are in no answer after the one that shows them once, no log record, no span and no audit
/// record, and the provider's key is shown masked (NFR-SEC-004).</item>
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
                    ["PrismRag:Host:Roles"] = "ingestion",
                    ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                    ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                    ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                    ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                    ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                },
                Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly],

                // What the exporters receive: every span that ended and every log record, after Prism-RAG's processors.
                Configure = builder =>
                {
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
    public async Task Sam_reviews_the_permission_matrix_and_the_audit_log__runs_the_isolation_suite__and_finds_no_content_or_secret_leaked()
    {
        using var sam = await ClientAsync(Sam, "Sam", bootstrap: true);
        using var olga = await ClientAsync("olga@example.com", "Olga");
        var team = (await olga.V1.Workspaces.PostAsync(new CreateWorkspaceRequest { Name = "Alpha" }, cancellationToken: Cancellation))!.Id!;
        olga.Workspace = team;
        var providerKey = ScriptedModelProvider.ValidKey;
        await OkAsync(olga, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = providerKey });
        await OkAsync(olga, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "echo", apiKey = providerKey, settings = new Dictionary<string, string> { ["mode"] = "echo" } });
        await OkAsync(olga, HttpMethod.Put, "api/v1/default-models/embedding", new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        await OkAsync(olga, HttpMethod.Put, "api/v1/default-models/chat", new { model = $"{ScriptedModelProvider.ChatModel}@echo@{ScriptedModelProvider.ProviderId}" });
        var members = new Dictionary<string, PrismRagClient>(StringComparer.Ordinal) { ["owner"] = olga };
        foreach (var role in new[] { "admin", "editor", "viewer" })
        {
            members[role] = await MemberAsync(olga, team, $"{role}@example.com", role);
        }

        // Step 1: the documented matrix is the enforced one.
        var documented = DocumentedMatrix();
        var probes = Probes(team);
        documented.Keys.Should().BeEquivalentTo(probes.Keys, "the journey tries every row of the documented matrix, and no other");
        var mismatches = new List<string>();
        foreach (var (row, cells) in documented)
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

        // Step 1: the audit log shows the sharing changes of the team.
        var viewerId = (await OkAsync(members["viewer"], HttpMethod.Get, "api/v1/me")).GetProperty("id").GetString()!;
        var audited = (await OkAsync(olga, HttpMethod.Post, "api/v1/datasets", new { name = "Audited", sharingScope = "workspace" })).GetProperty("id").GetString()!;
        var (changed, _) = await PatchAsync(olga, $"api/v1/datasets/{audited}", new { sharingScope = "private" });
        changed.Should().Be(HttpStatusCode.OK);
        var grant = (await OkAsync(olga, HttpMethod.Post, $"api/v1/datasets/{audited}/grants", new { principalKind = "user", principalId = viewerId, role = "editor" })).GetProperty("id").GetString()!;
        await OkAsync(olga, HttpMethod.Delete, $"api/v1/datasets/{audited}/grants/{grant}");
        var log = (await OkAsync(sam, HttpMethod.Get, $"api/v1/admin/audit?workspace={team}&limit=200")).EnumerateArray().ToList();
        log.Should().Contain(record => record.GetProperty("action").GetString() == "dataset.sharing_change" && record.GetProperty("targetId").GetString() == audited
            && record.GetProperty("outcome").GetString() == "success" && record.GetProperty("details").GetProperty("sharingScope").GetString() == "private", "a change of sharing scope is audited, with the new scope");
        log.Should().Contain(record => record.GetProperty("action").GetString() == "resource.grant" && record.GetProperty("targetId").GetString() == audited, "a grant is audited");
        log.Should().Contain(record => record.GetProperty("action").GetString() == "resource.revoke_grant" && record.GetProperty("targetId").GetString() == audited, "a grant taken back is audited");
        log.Should().OnlyContain(record => record.GetProperty("workspace").GetString() == team, "the viewer filters by workspace");
        var exported = await ExportAsync(sam, $"api/v1/admin/audit/export?workspace={team}");
        exported.Should().Contain(line => line.Contains("\"resource.grant\"", StringComparison.Ordinal)).And.Contain(line => line.Contains("\"dataset.sharing_change\"", StringComparison.Ordinal) && line.Contains(audited, StringComparison.Ordinal));
        (await OkAsync(sam, HttpMethod.Get, "api/v1/admin/audit/verify")).GetProperty("intact").GetBoolean().Should().BeTrue("the audit log's chain is unbroken");

        // Step 2: the isolation suite, a generated sample of it, reports no access across workspaces.
        var (called, leaks) = await IsolationSampleAsync(members["editor"], team);
        called.Should().BeGreaterThan(100, "the sample covers the routes of every seeded kind");
        leaks.Should().BeEmpty(string.Join('\n', leaks));

        // Step 3: an ingestion and a chat, then no content in the telemetry and no secret anywhere.
        var toolSecret = $"tc-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}";
        await OkAsync(olga, HttpMethod.Post, "api/v1/tool-credentials", new { name = "Ledger API", kind = "api-key", value = toolSecret });
        var hookSecret = (await OkAsync(olga, HttpMethod.Post, "api/v1/webhook-subscriptions", new { name = "Ledger hooks", address = "https://hooks.example.com/prismrag", events = new[] { "document.ingested" } })).GetProperty("secret").GetString()!;
        var apiKey = (await OkAsync(olga, HttpMethod.Post, "api/v1/api-keys", new { name = "Ledger", scopes = new[] { "datasets:read" } })).GetProperty("secret").GetString()!;
        var dataset = (await OkAsync(olga, HttpMethod.Post, "api/v1/datasets", new { name = "Ledger" })).GetProperty("id").GetString()!;
        var assistant = (await OkAsync(olga, HttpMethod.Post, "api/v1/assistants", new { name = "Ledger", chatModel = $"{ScriptedModelProvider.ChatModel}@echo@{ScriptedModelProvider.ProviderId}", datasets = new[] { dataset } })).GetProperty("id").GetString()!;
        await UploadAsync(olga, dataset, ("ledger.txt", DocumentText));
        await IngestedAsync(olga, dataset, 1);
        using (var asked = await olga.Http.PostAsJsonAsync(new Uri($"api/v1/assistants/{assistant}/completions", UriKind.Relative), new { question = Question }, Cancellation))
        {
            var stream = await asked.Content.ReadAsStringAsync(Cancellation);
            asked.StatusCode.Should().Be(HttpStatusCode.OK, stream);
            var answer = Events(stream).Single(found => found.Name == "message.completed").Data.GetProperty("answer").GetProperty("content").GetString();
            answer.Should().Contain("hammock", "the echoing model answers with the prompt, so the answer holds the content");
        }

        await Eventually.BecomesTrueAsync(() => _spans.Any(span => span.GetTagItem(TelemetryAttributes.GenAiOperation) as string == "chat"), "the chat's span has ended", TimeSpan.FromSeconds(30), Cancellation);
        _metrics.Observe();
        var secrets = new[] { providerKey, toolSecret, hookSecret, apiKey };
        var spans = _spans.Select(TextOf).ToList();
        Leaks(spans, _content).Should().BeEmpty("no span holds content");
        Leaks(_logs, _content).Should().BeEmpty("no log record holds content");
        Leaks(_metrics.Texts, _content).Should().BeEmpty("no metric holds content");
        spans.Should().Contain(span => span.Contains("chat", StringComparison.Ordinal), "the chat was traced").And.HaveCountGreaterThan(10);
        Leaks(spans, secrets).Should().BeEmpty("no span holds a secret");
        Leaks(_logs, secrets).Should().BeEmpty("no log record holds a secret");

        // Masked in the answers that show the resources again, and in the audit log.
        var instances = await OkAsync(olga, HttpMethod.Get, "api/v1/provider-instances");
        instances.EnumerateArray().Should().OnlyContain(instance => instance.GetProperty("credentialHint").GetString()!.StartsWith('•'), "the provider's key is shown masked");
        List<string> reads =
        [
            instances.ToString(),
            (await OkAsync(olga, HttpMethod.Get, "api/v1/tool-credentials")).ToString(),
            (await OkAsync(olga, HttpMethod.Get, "api/v1/webhook-subscriptions")).ToString(),
            (await OkAsync(olga, HttpMethod.Get, "api/v1/api-keys")).ToString(),
            .. await ExportAsync(sam, $"api/v1/admin/audit/export?workspace={team}"),
        ];
        Leaks(reads, secrets).Should().BeEmpty("no answer after the first and no audit record holds a secret");

        // The last cell of the matrix: only the owner deletes the team.
        (await SendAsync(olga, HttpMethod.Delete, $"api/v1/workspaces/{team}")).Status.Should().Be(HttpStatusCode.Accepted);
        foreach (var member in members.Values)
        {
            member.Dispose();
        }
    }

    // The role matrix of product document 02, section 1.1: each row, and each role's cell (✔, —, or a condition).
    private static Dictionary<string, Dictionary<string, string>> DocumentedMatrix()
    {
        var text = File.ReadAllText(Path.Combine(ComposeFixture.SolutionRoot(), "..", "product", "02-functional-requirements.md"));
        var section = text[text.IndexOf("### 1.1 Role matrix", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("\n\n", section.IndexOf("|---", StringComparison.Ordinal), StringComparison.Ordinal)];
        var lines = section.Split('\n').Where(line => line.StartsWith('|')).Select(line => line.Trim().Trim('|').Split('|').Select(cell => cell.Trim()).ToArray()).ToList();
        var roles = lines[0].Skip(1).Select(role => role switch { "Owner" => "owner", "Admin" => "admin", "Editor" => "editor", "Viewer" => "viewer", _ => role }).ToArray();
        roles.Should().Equal("owner", "admin", "editor", "viewer");
        return lines.Skip(2).ToDictionary(
            row => row[0],
            row => roles.Select((role, index) => (role, row[index + 1])).ToDictionary(cell => cell.role, cell => cell.Item2, StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    // For each row of the matrix, the call that tries it as a role, and what the deployment then allows: ✔, — or "own only".
    private static Dictionary<string, Func<Dictionary<string, PrismRagClient>, string, Task<string>>> Probes(string team)
    {
        string? shared = null;
        async Task<string> SharedAsync(Dictionary<string, PrismRagClient> members) =>
            shared ??= (await OkAsync(members["owner"], HttpMethod.Post, "api/v1/datasets", new { name = "Shared manual", sharingScope = "workspace" })).GetProperty("id").GetString()!;
        async Task<string> NewDatasetAsync(PrismRagClient creator) =>
            (await OkAsync(creator, HttpMethod.Post, "api/v1/datasets", new { name = $"Shared {Unique()}", sharingScope = "workspace" })).GetProperty("id").GetString()!;

        return new(StringComparer.Ordinal)
        {
            ["Use shared datasets, assistants, agents, search apps"] = async (members, role) =>
                Cell(await SendAsync(members[role], HttpMethod.Get, $"api/v1/datasets/{await SharedAsync(members)}")),
            ["Create resources; upload, parse, edit and delete documents and chunks in shared datasets"] = async (members, role) =>
                Cell(await SendAsync(members[role], HttpMethod.Post, "api/v1/datasets", new { name = $"Created by the {role} {Unique()}" })),
            ["Edit configuration of shared datasets, agents, pipelines, memories"] = async (members, role) =>
                Cell(await PatchAsync(members[role], $"api/v1/datasets/{await SharedAsync(members)}", new { description = $"Edited by the {role}" })),
            ["Delete a shared resource; change its sharing scope"] = async (members, role) =>
            {
                // Another's shared dataset, then one of the role's own.
                var others = Cell(await SendAsync(members[role], HttpMethod.Delete, $"api/v1/datasets/{await NewDatasetAsync(members[role == "owner" ? "admin" : "owner"])}"));
                if (others == "✔" || role == "viewer")
                {
                    return others;
                }

                return Cell(await SendAsync(members[role], HttpMethod.Delete, $"api/v1/datasets/{await NewDatasetAsync(members[role])}")) == "✔" ? "own only" : others;
            },
            ["Manage model providers, default models, connectors, channels"] = async (members, role) =>
                Cell(await SendAsync(members[role], HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = $"by-{role}-{Unique()}", apiKey = ScriptedModelProvider.ValidKey })),
            ["Invite and remove members; change roles"] = async (members, role) =>
                Cell(await SendAsync(members[role], HttpMethod.Post, $"api/v1/workspaces/{team}/invitations", new { email = $"invited-{Unique()}@example.com", role = "viewer" })),
            ["View usage and audit log; set the workspace's retention; export the workspace"] = async (members, role) =>
                Cell(await SendAsync(members[role], HttpMethod.Get, $"api/v1/workspaces/{team}/usage")),

            // The owner's cell is tried last, when the journey is over: deleting the team ends it.
            ["Delete or transfer the workspace"] = async (members, role) =>
                role == "owner" ? "✔" : Cell(await SendAsync(members[role], HttpMethod.Delete, $"api/v1/workspaces/{team}")),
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
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static string Cell((HttpStatusCode Status, JsonElement Body) answer) =>
        (int)answer.Status is >= 200 and < 300 ? "✔"
        : answer.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound ? "—"
        : $"{(int)answer.Status} {answer.Body}";

    private static string Unique() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));

    // A second team, Bravo, with a resource of each kind; every route that names one of them, called by a member of Alpha
    // with her session and with a key of hers that holds every scope. Answers how many calls were made, and what leaked.
    private async Task<(int Called, List<string> Leaks)> IsolationSampleAsync(PrismRagClient alphaMember, string alpha)
    {
        using var bob = await ClientAsync("bob@example.com", "Bob");
        var bravoName = $"Bravo-{Unique()}";
        var bravo = (await bob.V1.Workspaces.PostAsync(new CreateWorkspaceRequest { Name = bravoName }, cancellationToken: Cancellation))!.Id!;
        bob.Workspace = bravo;
        var secrets = new List<string> { bravoName, "bob@example.com" };
        string Secret(string stem)
        {
            var value = $"{stem}-{Unique()}";
            secrets.Add(value);
            return value;
        }

        var ids = new Dictionary<string, string>(StringComparer.Ordinal) { ["workspaceId"] = bravo };
        var instance = Secret("instance");
        ids["instanceId"] = (await OkAsync(bob, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = instance, apiKey = ScriptedModelProvider.ValidKey })).GetProperty("id").GetString()!;
        await OkAsync(bob, HttpMethod.Put, "api/v1/default-models/embedding", new { model = $"{ScriptedModelProvider.EmbeddingModel}@{instance}@{ScriptedModelProvider.ProviderId}" });
        var datasetName = Secret("dataset");
        ids["datasetId"] = (await OkAsync(bob, HttpMethod.Post, "api/v1/datasets", new { name = datasetName, sharingScope = "workspace" })).GetProperty("id").GetString()!;
        var document = $"{Secret("document")}.txt";
        await UploadAsync(bob, ids["datasetId"], (document, "Bravo's own text."));
        await IngestedAsync(bob, ids["datasetId"], 1);
        ids["documentId"] = (await OkAsync(bob, HttpMethod.Get, $"api/v1/datasets/{ids["datasetId"]}/documents")).GetProperty("items")[0].GetProperty("id").GetString()!;
        ids["assistantId"] = (await OkAsync(bob, HttpMethod.Post, "api/v1/assistants", new { name = Secret("assistant"), chatModel = $"{ScriptedModelProvider.ChatModel}@{instance}@{ScriptedModelProvider.ProviderId}" })).GetProperty("id").GetString()!;
        ids["conversationId"] = (await OkAsync(bob, HttpMethod.Post, $"api/v1/assistants/{ids["assistantId"]}/conversations", new { title = Secret("conversation") })).GetProperty("id").GetString()!;
        ids["agentId"] = (await OkAsync(bob, HttpMethod.Post, "api/v1/agents", new { name = Secret("agent") })).GetProperty("id").GetString()!;
        ids["subscriptionId"] = (await OkAsync(bob, HttpMethod.Post, "api/v1/webhook-subscriptions", new { name = Secret("hooks"), address = "https://hooks.example.com/bravo", events = new[] { "document.failed" } })).GetProperty("subscription").GetProperty("id").GetString()!;
        ids["credentialId"] = (await OkAsync(bob, HttpMethod.Post, "api/v1/tool-credentials", new { name = Secret("credential"), kind = "api-key", value = Secret("value") })).GetProperty("id").GetString()!;

        var key = (await OkAsync(alphaMember, HttpMethod.Post, "api/v1/api-keys", new { name = "Every scope", scopes = new[] { "datasets:read", "datasets:write", "chat:use", "agents:run", "admin" } })).GetProperty("secret").GetString()!;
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
                    // The public routes take an embed token alone, and refuse a session or a key before anything else.
                    var refused = response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden
                        || (response.StatusCode == HttpStatusCode.Unauthorized && pattern.StartsWith("/api/v1/public/", StringComparison.Ordinal));
                    if (!refused)
                    {
                        leaks.Add($"{method} {pattern} as {name}: answered {(int)response.StatusCode}");
                    }

                    leaks.AddRange(secrets.Where(secret => body.Contains(secret, StringComparison.OrdinalIgnoreCase)).Select(secret => $"{method} {pattern} as {name}: the answer holds '{secret}'"));
                }
            }
        }

        (await OkAsync(bob, HttpMethod.Get, $"api/v1/datasets/{ids["datasetId"]}")).GetProperty("name").GetString().Should().Be(datasetName, "the calls changed nothing of Bravo");
        return (called, leaks);
    }

    private async Task<PrismRagClient> ClientAsync(string email, string name, bool bootstrap = false)
    {
        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });
        if (bootstrap)
        {
            await client.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = email, Password = ApiTestHost.Password, DisplayName = name }, cancellationToken: Cancellation);
        }
        else
        {
            await client.V1.Auth.Register.PostAsync(new RegisterRequest { Email = email, Password = ApiTestHost.Password, DisplayName = name }, cancellationToken: Cancellation);
        }

        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = email, Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        return client;
    }

    // A user who registers and joins the team with the role, signed in and acting in it.
    private async Task<PrismRagClient> MemberAsync(PrismRagClient owner, string team, string email, string role)
    {
        var member = await ClientAsync(email, role);
        var invitation = await owner.V1.Workspaces[team].Invitations.PostAsync(new InviteMemberRequest { Email = email, Role = role }, cancellationToken: Cancellation);
        await member.V1.Invitations[Uri.UnescapeDataString(invitation!.Link!.Split("token=")[1])].Accept.PostAsync(cancellationToken: Cancellation);
        member.Workspace = team;
        return member;
    }

    private static async Task<IReadOnlyList<string>> ExportAsync(PrismRagClient client, string path)
    {
        using var response = await client.Http.GetAsync(new Uri(path, UriKind.Relative), Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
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
