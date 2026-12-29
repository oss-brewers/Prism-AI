using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Prism.Studio.E2E.Tests;
using Prism.Studio.Host;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>Switches for what the gallery's end-to-end tests exercise before the work packages that serve it are merged.</summary>
internal static class GalleryConditions
{
    /// <summary>Whether an agent's knowledge of a context layer runs: retrieval from the layer's Prism-RAG during the agent's run, which T10.5
    /// (knowledge and memory on an agent; citations) serves. Until it is merged, the three assistants are created, validated and published with their
    /// layers, and their chat runs are skipped with this reason. Switch it on at the merge of T10.5.</summary>
    public const bool AgentKnowledgeRuns = false;

    /// <summary>The reason a test gives while <see cref="AgentKnowledgeRuns"/> is off.</summary>
    public const string AgentKnowledgeWaits = "An agent's knowledge of a context layer runs from T10.5: switch on GalleryConditions.AgentKnowledgeRuns at its merge.";
}

/// <summary>Studio's whole host in this process, with every role, on a migrated database of its own and a scripted model behind Prism Gateway (the
/// end-to-end tier of design 09, section 5.1, in process: the context plane's package is loaded here). With Prism-RAG's hosts, the context plane
/// is enabled and the workspace acme has a binding of each, signed with the host's shared key, which a secret of the workspace holds.</summary>
internal sealed class GalleryHost : IAsyncDisposable
{
    public const string AdminKey = "dev-gallery-admin-0123456789abcdef";

    private readonly WebApplication _app;

    private GalleryHost(WebApplication app, ScriptedModelServer model, string owner)
    {
        _app = app;
        Model = model;
        Owner = owner;
        Client = app.GetTestClient();
        Client.Timeout = TimeSpan.FromSeconds(180);
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminKey);
    }

    public ScriptedModelServer Model { get; }

    public string Owner { get; }

    public HttpClient Client { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Starts the host; with Prism-RAG's hosts given by binding, the context plane with a binding of each.</summary>
    public static async Task<GalleryHost> StartAsync(PostgreSqlFixture postgres, IReadOnlyDictionary<string, PrismRagHost>? bindings = null)
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        var model = await ScriptedModelServer.StartAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var settings = new Dictionary<string, string?>
        {
            ["Prism:Studio:Host:Roles"] = "all",
            ["Prism:Studio:Host:PublicAddress"] = PrismRagHost.Issuer,
            ["Prism:Studio:Stores:PostgreSql:ConnectionString"] = connection,
            ["Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport"] = "true",
            ["Prism:Agents:Stores:PostgreSql:AllowInsecureTransport"] = "true",
            ["Prism:Gateway:Connections:openai:Endpoint"] = new Uri(model.Address, "v1/").ToString(),
            ["Prism:Gateway:Connections:openai:Credential"] = "openai-test",
            ["Prism:Gateway:Connections:openai:AllowInsecureTransport"] = "true",
            ["Prism:Gateway:Secrets:openai-test"] = "sk-test-not-a-real-key",
            ["Prism:Gateway:Catalogue:openai/gpt-test:Kind"] = "Chat",
            ["Prism:Gateway:Catalogue:openai/gpt-test:Capabilities:0"] = "Streaming",
            ["Prism:Gateway:Catalogue:openai/gpt-test:Capabilities:1"] = "Tools",
            ["Prism:Gateway:Defaults:chat"] = "openai/gpt-test",
            ["Prism:Studio:Http:Outbound:AllowPrivateNetworks"] = "true",
            ["Prism:Studio:Runtime:ContentKey"] = Convert.ToBase64String("a gallery content key of 32 b!!!"u8.ToArray()),
            ["Prism:Studio:Development:Keys:0:Key"] = AdminKey,
            ["Prism:Studio:Development:Keys:0:Workspace"] = "acme",
            ["Prism:Studio:Development:Keys:0:Subject"] = "user:0195f0a0-0000-7000-8000-0000000000aa",
            ["Prism:Studio:Development:Keys:0:Role"] = "Admin",
        };
        if (bindings is { Count: > 0 })
        {
            settings["Prism:Studio:Planes:Context:Enabled"] = "true";
            var i = 0;
            foreach (var rag in bindings.Values)
            {
                settings[$"Prism:Studio:Planes:Context:AllowedEndpoints:{i++}"] = rag.Address.ToString();
            }
        }

        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddPrismStudioHost();
        var app = builder.Build();
        app.MapPrismStudioHost();
        await app.StartAsync(Ct);
        var host = new GalleryHost(app, model, owner);
        await host.WorkspaceAsync();
        foreach (var (slug, rag) in bindings ?? new Dictionary<string, PrismRagHost>())
        {
            await host.SendAsync(HttpMethod.Put, $"secrets/{slug}-key", new { value = rag.SharedKey }, HttpStatusCode.OK);
            await host.SendAsync(HttpMethod.Post, "context-bindings", new { id = slug, name = slug, mode = "http", url = rag.Address.ToString(), credentialSecret = $"{slug}-key" }, HttpStatusCode.Created);
        }

        return host;
    }

    private async Task WorkspaceAsync()
    {
        await using var db = new NpgsqlConnection(Owner);
        await db.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now()) ON CONFLICT (id) DO NOTHING", db);
        await command.ExecuteNonQueryAsync(Ct);
    }

    public async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, HttpStatusCode expected)
    {
        using var request = new HttpRequestMessage(method, new Uri(path.StartsWith('/') ? path : "/api/v1/workspaces/acme/" + path, UriKind.Relative));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is HttpContent content)
        {
            request.Content = content;
        }
        else if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(expected, $"{method} {path}: {text}");
        return text.Length > 0 && text[0] is '{' or '[' ? JsonElement.Parse(text) : default;
    }

    /// <summary>Creates a solution from a template, then validates, publishes and (for a layer) activates each design, layers first; answers the
    /// solution's designs by slug and kind.</summary>
    public async Task<IReadOnlyList<(string Slug, string Kind)>> CreateAndPublishAsync(string template, string solution)
    {
        var listed = await SendAsync(HttpMethod.Get, "gallery", null, HttpStatusCode.OK);
        var entry = listed.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == template);
        var made = await SendAsync(HttpMethod.Post, "solutions:from-template", new { template, name = entry.GetProperty("name").GetString(), slug = solution }, HttpStatusCode.Created);
        made.GetProperty("slug").GetString().Should().Be(solution);
        var designs = entry.GetProperty("designs").EnumerateArray().Select(d => (Slug: d.GetProperty("slug").GetString()!, Kind: d.GetProperty("kind").GetString()!))
            .OrderBy(d => d.Kind == "context" ? 0 : d.Kind == "agent" ? 1 : 2).ToList();
        foreach (var (slug, kind) in designs)
        {
            var path = $"solutions/{solution}/designs/{slug}";
            var draft = await SendAsync(HttpMethod.Get, $"{path}/draft", null, HttpStatusCode.OK);
            var hash = draft.GetProperty("documentHash").GetString();
            var checklist = await SendAsync(HttpMethod.Post, $"{path}/draft:validate", new { baseHash = hash }, HttpStatusCode.OK);
            checklist.GetProperty("counts").GetProperty("error").GetInt32().Should().Be(0, $"{slug}: {checklist}");
            var published = await SendAsync(HttpMethod.Post, $"{path}:publish", new { draftHash = hash, notes = "From the gallery." }, HttpStatusCode.Created);
            published.GetProperty("version").GetProperty("number").GetInt32().Should().Be(1);
            if (kind == "context")
            {
                var activated = await SendAsync(HttpMethod.Post, $"{path}:activate", new { version = 1 }, HttpStatusCode.OK);
                activated.GetProperty("activated").GetBoolean().Should().BeTrue(activated.ToString());
            }
        }

        return designs;
    }

    /// <summary>Makes a chat app of a design live on its version 1, asks it one question, and answers the run when it has ended.</summary>
    public async Task<JsonElement> AskAsync(string design, string question)
    {
        var app = design.Replace('/', '-');
        await SendAsync(HttpMethod.Post, "apps", new { slug = app, name = app, kind = "chat", design }, HttpStatusCode.Created);
        await SendAsync(HttpMethod.Put, $"apps/{app}/live", new { version = 1, reason = "From the gallery." }, HttpStatusCode.OK);
        var started = await SendAsync(HttpMethod.Post, $"apps/{app}/sessions/new/messages", new { text = question }, HttpStatusCode.Accepted);
        var run = started.GetProperty("runId").GetString()!;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(120);
        JsonElement body = default;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var response = await Client.GetAsync(new Uri($"/api/v1/workspaces/acme/runs/{run}", UriKind.Relative), Ct);
            body = JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct));
            if (response.IsSuccessStatusCode && body.GetProperty("status").GetString() is "completed" or "failed" or "cancelled")
            {
                break;
            }

            await Task.Delay(500, Ct);
        }

        return body;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        await Model.DisposeAsync();
    }
}
