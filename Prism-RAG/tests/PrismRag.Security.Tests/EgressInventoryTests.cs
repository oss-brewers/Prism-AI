using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Search;
using PrismRag.Identity.Contracts;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Security.Tests;

/// <summary>
/// The egress inventory (NFR-PRIV-001, NFR-PRIV-006, WP-9.10): while the API host serves a journey through its public
/// surfaces (sign-up, a team, a provider, a dataset and its documents, retrieval, an assistant's completion, the
/// OpenAI-compatible API and the MCP server), every name the process resolves and every connection it opens is recorded
/// from the runtime's own networking events. The only destinations are the ones the deployment configured: here, its
/// database. No usage beacon, no update check, no telemetry endpoint it was not given. The journey runs on the in-process
/// host rather than the end-to-end suite's containers, whose traffic this process cannot see.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class EgressInventoryTests(PostgresFixture server) : IAsyncLifetime
{
    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };
    private SecurityHost _host = null!;

    // With the standard text analyser, which retrieval needs, as a deployment has it.
    public async ValueTask InitializeAsync() => _host = await SecurityHost.StartAsync(server, new SecurityHostOptions
    {
        Settings = new Dictionary<string, string?> { ["PrismRag:Plugins:Load:Enabled:1"] = "analysis.standard" },
        Plugins = [typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly],
    });

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_journey_through_the_public_surfaces__reaches_only_the_configured_endpoints()
    {
        var database = new NpgsqlConnectionStringBuilder(_host.Database);
        using var recorder = new EgressRecorder();

        await JourneyAsync();

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { database.Host!, "localhost" };
        // In the evidence pack's run (WP-10.7), what the journey reached is the observed half of the data-flow inventory.
        EvidenceOutput.Write("data-flow/egress-observed.json", JsonSerializer.Serialize(
            new
            {
                journey = "sign-up, a team, a provider, a dataset and a document, retrieval, a completion of an assistant, the OpenAI-compatible API, the MCP server",
                configured = new[] { $"database {database.Host}:{database.Port}" },
                resolved = recorder.Resolved.Order(StringComparer.OrdinalIgnoreCase),
                connected = recorder.Connected.Select(endpoint => endpoint.ToString()).Order(StringComparer.Ordinal),
                unconfigured = recorder.Resolved.Where(name => !allowed.Contains(name)).Order(StringComparer.OrdinalIgnoreCase),
            },
            _indented));
        recorder.Resolved.Should().OnlyContain(name => allowed.Contains(name), "only the configured endpoints' names are resolved");
        recorder.Connected.Should().NotBeEmpty("the recorder sees the connections the host opens, its database's among them");
        recorder.Connected.Should().OnlyContain(endpoint => IPAddress.IsLoopback(endpoint.Address) && endpoint.Port == database.Port, "the only connections are to the configured database");
    }

    [Fact]
    public void The_recorder__reads_the_runtimes_socket_addresses()
    {
        EgressRecorder.Parse(new IPEndPoint(IPAddress.Loopback, 443).Serialize().ToString()).Should().Be(new IPEndPoint(IPAddress.Loopback, 443));
        EgressRecorder.Parse(new IPEndPoint(IPAddress.IPv6Loopback, 80).Serialize().ToString()).Should().Be(new IPEndPoint(IPAddress.IPv6Loopback, 80));
        EgressRecorder.Parse("InterNetwork:16:{1,187,127,0,0,1,0,0,0,0,0,0,0,0}").Should().Be(new IPEndPoint(IPAddress.Loopback, 443));
        EgressRecorder.Parse("Unix:110:{1,0,47,116,109,112}").Should().BeNull("a local socket is not egress");
    }

    private async Task JourneyAsync()
    {
        await _host.AdministratorAsync();
        var owner = await _host.SignUpAsync("journey");
        var member = await _host.SignUpAsync("journey-member");
        var team = await SecurityHost.TeamAsync(owner, "Journey", (member, "editor"));
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, team, "workspace");
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("# Leave\n\nAnnual leave is twenty-five days.\n")), "files", "leave.md");
            (await owner.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/documents?autoParse=true", form, team)).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        // The index's collection exists once a first document of the dimension is indexed; made here, as the ingestion would.
        await _host.App.Services.GetRequiredService<ISearchIndexProvider>().EnsureCollectionAsync(ChunkCollection.Spec(64), TestContext.Current.CancellationToken);
        (await owner.SendAsync(HttpMethod.Post, "/api/v1/retrieval", new { question = "How long is annual leave?", datasets = new[] { dataset } }, team)).StatusCode.Should().Be(HttpStatusCode.OK);
        // An assistant on a provider instance that echoes, so that the completion runs end to end in this process.
        using var echo = await owner.SendAsync(HttpMethod.Post, "/api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "echo", apiKey = ScriptedModelProvider.ValidKey, settings = new Dictionary<string, string> { ["mode"] = "echo" } }, team);
        echo.StatusCode.Should().Be(HttpStatusCode.Created);
        using var made = await owner.SendAsync(HttpMethod.Post, "/api/v1/assistants", new { name = "Echo", chatModel = $"{ScriptedModelProvider.ChatModel}@echo@{ScriptedModelProvider.ProviderId}" }, team);
        var assistant = (await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(made)).GetProperty("id").GetString()!;
        using (var completion = await owner.SendAsync(HttpMethod.Post, $"/api/v1/assistants/{assistant}/completions", new { question = "How long is annual leave?", stream = false }, team))
        {
            completion.StatusCode.Should().Be(HttpStatusCode.OK, await completion.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        var key = await _host.KeyAsync(owner, team, "datasets:read", "chat:use");
        (await key.SendAsync(HttpMethod.Get, "/openai/v1/models")).StatusCode.Should().Be(HttpStatusCode.OK);
        using var client = _host.App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        using var initialize = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "egress", version = "1" } } }),
        };
        initialize.Headers.Accept.ParseAdd("application/json");
        initialize.Headers.Accept.ParseAdd("text/event-stream");
        var secret = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(await owner.SendAsync(HttpMethod.Post, "/api/v1/api-keys", new CreateApiKeyRequest("egress mcp", ["datasets:read"]), team))).Secret;
        initialize.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", secret);
        using (var mcp = await client.SendAsync(initialize, TestContext.Current.CancellationToken))
        {
            mcp.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // The ingestion the upload queued runs on a worker, which this API host is not: its stages' traffic (the parser
        // host, the embedding model, the search store) is the end-to-end suite's to observe.
    }

    /// <summary>Records the names the process resolves and the endpoints it connects to, from the runtime's networking events.</summary>
    private sealed class EgressRecorder : EventListener
    {
        private readonly ConcurrentBag<string> _resolved = [];
        private readonly ConcurrentBag<IPEndPoint> _connected = [];

        public IReadOnlyCollection<string> Resolved => [.. _resolved.Distinct(StringComparer.OrdinalIgnoreCase)];

        public IReadOnlyCollection<IPEndPoint> Connected => [.. _connected.Distinct()];

        /// <summary>The endpoint of a socket address as the runtime's events write it; null for one that is not on a network.</summary>
        public static IPEndPoint? Parse(string address)
        {
            var parts = address.Split(':', 3);
            if (parts.Length < 3 || !parts[2].StartsWith('{'))
            {
                return null;
            }

            // The bytes after the family: the port, then the IPv4 address; or the port, the flow information and the IPv6 address.
            var bytes = parts[2].Trim('{', '}').Split(',').Select(value => byte.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            var port = (bytes[0] << 8) | bytes[1];
            return parts[0] switch
            {
                "InterNetwork" => new IPEndPoint(new IPAddress(bytes.AsSpan(2, 4)), port),
                "InterNetworkV6" => new IPEndPoint(new IPAddress(bytes.AsSpan(6, 16)), port),
                _ => null,
            };
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name is "System.Net.NameResolution" or "System.Net.Sockets")
            {
                EnableEvents(eventSource, EventLevel.Informational, EventKeywords.All);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData.Payload is not { Count: > 0 } payload || payload[0] is not string value)
            {
                return;
            }

            if (eventData.EventName == "ResolutionStart")
            {
                _resolved.Add(value);
            }
            else if (eventData.EventName == "ConnectStart" && Parse(value) is { } endpoint)
            {
                _connected.Add(endpoint);
            }
        }
    }
}
