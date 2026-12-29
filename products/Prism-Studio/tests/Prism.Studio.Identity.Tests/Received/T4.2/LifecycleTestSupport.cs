using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Search;
using Prism.Studio.Identity.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace Prism.Studio.Identity.Tests;

/// <summary>A signed-in user of the whole API, with their browser.</summary>
internal sealed record ApiUser(BrowserClient Browser, UserId Id, string Email, string Name, WorkspaceId Personal);

/// <summary>
/// The whole API host, as production builds it, for the account lifecycle of WP-9.1: users sign up through the routes,
/// make teams, datasets, documents and conversations, and the host's ingestion workers run the deletion jobs when the
/// host is started with them.
/// </summary>
internal sealed class LifecycleApi : IAsyncDisposable
{
    private readonly List<BrowserClient> _browsers = [];

    private LifecycleApi(ApiTestHost host) => Host = host;

    public ApiTestHost Host { get; }

    public string Database => Host.Database;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Starts the host; with workers, it serves the ingestion queue, which runs the deletion jobs.</summary>
    public static async Task<LifecycleApi> StartAsync(PostgresFixture server, bool workers, IReadOnlyDictionary<string, string?>? settings = null, Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null)
    {
        var values = new Dictionary<string, string?>(settings ?? new Dictionary<string, string?>());
        if (workers)
        {
            values["Prism:Rag:Host:Roles"] = "ingestion";
            values["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "2";
            values["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text";
            values["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin";
            values["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100";
            values["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050";
        }

        return new LifecycleApi(await ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions
            {
                Settings = values,
                Configure = configure,
                Plugins = workers ? [typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly] : [],
            },
            Cancellation));
    }

    public BrowserClient NewBrowser()
    {
        var client = Host.App.GetTestClient();
        client.BaseAddress = Host.Address;
        var browser = new BrowserClient(client);
        _browsers.Add(browser);
        return browser;
    }

    /// <summary>Registers an account, signs it in, and waits for its personal workspace.</summary>
    public async Task<ApiUser> SignUpAsync(string name, string? email = null)
    {
        var browser = NewBrowser();
        email ??= $"user-{IdFactory.System.NewGuid():N}@example.com";
        await browser.RefreshAntiforgeryAsync();
        (await browser.PostAsync("/api/v1/auth/register", new RegisterRequest(email, ApiTestHost.Password, name))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest(email, ApiTestHost.Password))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await browser.RefreshAntiforgeryAsync();
        var profile = await ReadAsync<ProfileResponse>(await browser.GetAsync("/api/v1/me"));
        List<WorkspaceResponse> workspaces = [];
        await Eventually.BecomesTrueAsync(
            async () => (workspaces = await ReadAsync<List<WorkspaceResponse>>(await browser.GetAsync("/api/v1/workspaces"))).Count == 1,
            "the personal workspace follows from the registration event",
            cancellationToken: Cancellation);
        return new ApiUser(browser, profile.Id, email, name, workspaces[0].Id);
    }

    /// <summary>A workspace of the owner's, with the members given joined in their roles.</summary>
    public static async Task<WorkspaceId> TeamAsync(ApiUser owner, string name, params (ApiUser Member, string Role)[] members)
    {
        var team = (await ReadAsync<WorkspaceResponse>(await owner.Browser.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest(name)))).Id;
        foreach (var (member, role) in members)
        {
            var invitation = await ReadAsync<InvitationResponse>(await owner.Browser.PostAsync($"/api/v1/workspaces/{team}/invitations", new InviteMemberRequest(member.Email, role)));
            var token = Uri.UnescapeDataString(invitation.Link!.Split("token=")[1]);
            (await member.Browser.PostAsync($"/api/v1/invitations/{Uri.EscapeDataString(token)}/accept", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        return team;
    }

    /// <summary>A dataset in the workspace, with a model instance of the scripted provider that the integrations manager makes.</summary>
    public static async Task<(string Id, int Dimensions)> DatasetAsync(ApiUser owner, WorkspaceId workspace, string sharingScope = "workspace", ApiUser? integrations = null)
    {
        var maker = integrations ?? owner;
        maker.Browser.Workspace = workspace;
        var instance = $"instance-{IdFactory.System.NewGuid():N}";
        (await maker.Browser.PostAsync("/api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = instance, apiKey = ScriptedModelProvider.ValidKey })).StatusCode.Should().Be(HttpStatusCode.Created);
        owner.Browser.Workspace = workspace;
        var dataset = await ReadAsync<JsonElement>(await owner.Browser.PostAsync("/api/v1/datasets", new { name = $"dataset-{IdFactory.System.NewGuid():N}", sharingScope, embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@{instance}@{ScriptedModelProvider.ProviderId}" }));
        return (dataset.GetProperty("id").GetString()!, dataset.GetProperty("embeddingDimensions").GetInt32());
    }

    /// <summary>Uploads a text document to the dataset, parsed at once when asked to; its id.</summary>
    public static async Task<string> UploadAsync(ApiUser uploader, WorkspaceId workspace, string dataset, string name, string content, bool parse = false)
    {
        uploader.Browser.Workspace = workspace;
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(content)), "files", name);
        var uploaded = await ReadAsync<JsonElement>(await uploader.Browser.SendContentAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/documents{(parse ? "?autoParse=true" : string.Empty)}", body));
        return uploaded.EnumerateArray().Single().GetProperty("id").GetString()!;
    }

    /// <summary>Waits for the ingestion workers to parse and index the document.</summary>
    public static async Task IndexedAsync(ApiUser user, WorkspaceId workspace, string dataset, string document)
    {
        user.Browser.Workspace = workspace;
        await Eventually.BecomesTrueAsync(
            async () =>
            {
                var read = await ReadAsync<JsonElement>(await user.Browser.GetAsync($"/api/v1/datasets/{dataset}/documents/{document}"));
                var status = read.GetProperty("status").GetString();
                return status == "failed" ? throw new InvalidOperationException($"The document failed to ingest: {read}") : status == "succeeded";
            },
            "the ingestion worker parses and indexes the document",
            TimeSpan.FromMinutes(2),
            Cancellation);
    }

    /// <summary>Waits for the audit record of an action about a target, written when a job completes.</summary>
    public async Task CompletedAsync(string action, string target) =>
        await Eventually.BecomesTrueAsync(
            async () => await ScalarAsync("SELECT count(*) FROM audit_events WHERE action = @p0 AND target_id = @p1", action, target) > 0,
            $"the job records {action} when it is done",
            TimeSpan.FromMinutes(2),
            Cancellation);

    /// <summary>How many index records the chunks collection of the dimensions holds in the scope of the dataset, unavailable ones too.</summary>
    public async Task<int> RecordsAsync(int dimensions, WorkspaceId workspace, string dataset)
    {
        var index = Host.App.Services.GetRequiredService<ISearchIndexProvider>().GetIndex(CollectionName.Chunks(dimensions));
        var count = 0;
        await foreach (var _ in index.ScanAsync(new ScanRequest(new IndexScope(workspace, DatasetId.Parse(dataset))) { IncludeUnavailable = true }, Cancellation))
        {
            count++;
        }

        return count;
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        response.IsSuccessStatusCode.Should().BeTrue($"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web)!;
    }

    public static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        using var document = body.Length > 0 ? JsonDocument.Parse(body) : null;
        return document?.RootElement.TryGetProperty("code", out var code) == true ? code.GetString() : null;
    }

    /// <summary>A count from the database, past every layer, with positional parameters <c>@p0</c>, <c>@p1</c>, ….</summary>
    public async Task<long> ScalarAsync(string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        for (var index = 0; index < parameters.Length; index++)
        {
            command.Parameters.AddWithValue($"p{index}", parameters[index]);
        }

        return Convert.ToInt64(await command.ExecuteScalarAsync(Cancellation), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The tables of the database that have the column given, with how many of their rows hold the value.</summary>
    public async Task<IReadOnlyDictionary<string, long>> RowsWithAsync(string column, Guid value)
    {
        var tables = await TablesWithColumnAsync(column);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            counts[table] = await ScalarAsync($"SELECT count(*) FROM \"{table}\" WHERE \"{column}\" = @p0", value);
        }

        return counts;
    }

    /// <summary>
    /// Every text, JSON or array column of every table (partitions through their parents) whose value holds the text
    /// given, case ignored, as table.column with the number of rows.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, long>> TextOccurrencesAsync(string text)
    {
        var columns = new List<(string Table, string Column)>();
        await using (var connection = new NpgsqlConnection(Database))
        {
            await connection.OpenAsync(Cancellation);
            await using var command = new NpgsqlCommand(
                """
                SELECT c.table_name, c.column_name
                FROM information_schema.columns c
                JOIN pg_class k ON k.relname = c.table_name
                JOIN pg_namespace n ON n.oid = k.relnamespace AND n.nspname = c.table_schema
                WHERE c.table_schema = current_schema() AND k.relkind IN ('r', 'p') AND NOT k.relispartition
                  AND (c.data_type IN ('text', 'character varying', 'jsonb', 'json', 'ARRAY') OR c.udt_name = 'citext')
                ORDER BY 1, 2
                """,
                connection);
            await using var reader = await command.ExecuteReaderAsync(Cancellation);
            while (await reader.ReadAsync(Cancellation))
            {
                columns.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        var found = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (table, column) in columns)
        {
            var count = await ScalarAsync($"SELECT count(*) FROM \"{table}\" WHERE \"{column}\"::text ILIKE '%' || @p0 || '%'", text);
            if (count > 0)
            {
                found[$"{table}.{column}"] = count;
            }
        }

        return found;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var browser in _browsers)
        {
            browser.Dispose();
        }

        await Host.DisposeAsync();
    }

    private async Task<List<string>> TablesWithColumnAsync(string column)
    {
        var tables = new List<string>();
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(
            """
            SELECT c.table_name
            FROM information_schema.columns c
            JOIN pg_class k ON k.relname = c.table_name
            JOIN pg_namespace n ON n.oid = k.relnamespace AND n.nspname = c.table_schema
            WHERE c.table_schema = current_schema() AND c.column_name = @column AND k.relkind IN ('r', 'p') AND NOT k.relispartition
            ORDER BY 1
            """,
            connection);
        command.Parameters.AddWithValue("column", column);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        while (await reader.ReadAsync(Cancellation))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }
}
