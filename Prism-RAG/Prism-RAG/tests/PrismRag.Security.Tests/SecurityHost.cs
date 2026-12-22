using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Api;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Security.Tests;

[CollectionDefinition(Name)]
public sealed class SecurityDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Security database";
}

/// <summary>A caller of the API: a browser with its cookies and anti-forgery token, or a client with a bearer key, or nobody.</summary>
internal sealed class Caller(HttpClient client, string name)
{
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);
    private string? _antiforgery;

    public string Name { get; } = name;

    public UserId User { get; set; }

    public string Email { get; set; } = string.Empty;

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, WorkspaceId? workspace = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = body is HttpContent given ? given : body is null && method == HttpMethod.Get ? null : JsonContent.Create(body ?? new { }),
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (workspace is { } named)
        {
            request.Headers.Add(WorkspaceHeaders.WorkspaceId, named.ToString());
        }

        if (_antiforgery is not null && method != HttpMethod.Get)
        {
            request.Headers.Add("X-CSRF-TOKEN", _antiforgery);
        }

        return await SendAsync(request);
    }

    // Keeps the cookies the server sets, as a browser does.
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        if (_cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
        }

        // Answered once the headers arrive, so that a stream that never ends, such as the progress stream, answers too.
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        foreach (var header in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            var pair = header.Split(';')[0];
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            var value = pair[(separator + 1)..];
            if (value.Length == 0 || header.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
            {
                _cookies.Remove(pair[..separator]);
            }
            else
            {
                _cookies[pair[..separator]] = value;
            }
        }

        return response;
    }

    public async Task RefreshAntiforgeryAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/antiforgery");
        using var response = await SendAsync(request);
        _antiforgery = (await response.Content.ReadFromJsonAsync<AntiforgeryResponse>(TestContext.Current.CancellationToken))!.Token;
    }

    public override string ToString() => Name;
}

/// <summary>What a suite changes in the host it starts (WP-9.10).</summary>
internal sealed class SecurityHostOptions
{
    /// <summary>The text a setting's value holds where the host's own database is to be named.</summary>
    public const string DatabasePlaceholder = "{database}";

    /// <summary>Settings added after the suite's own; <see cref="DatabasePlaceholder"/> stands for the host's database.</summary>
    public IReadOnlyDictionary<string, string?> Settings { get; init; } = new Dictionary<string, string?>();

    /// <summary>Plugin assemblies compiled in beside the in-memory plugin.</summary>
    public IReadOnlyList<System.Reflection.Assembly> Plugins { get; init; } = [];

    /// <summary>A web root with a built client, so that the host serves its entry page and files; none by default.</summary>
    public string? WebRoot { get; init; }

    /// <summary>Services the suite adds or replaces.</summary>
    public Action<IServiceCollection>? Services { get; init; }

    /// <summary>Routes the suite adds before the host's own pipeline is closed.</summary>
    public Action<WebApplication>? Endpoints { get; init; }

    /// <summary>Statements run on the migrated database before the host starts, such as a plugin's own schema.</summary>
    public IReadOnlyList<string> Schema { get; init; } = [];
}

/// <summary>
/// The API host as production builds it, on a test server, with the in-memory plugin and its own PostgreSQL
/// database, migrated as the migrator migrates it. Registration is open and no email is sent, so that an invitation
/// hands its link to the inviter.
/// </summary>
internal sealed class SecurityHost : IAsyncDisposable
{
    public const string Password = "a long enough passphrase";

    /// <summary>The one-time code the host is given, so that the suite can create the platform administrator.</summary>
    public const string BootstrapCode = "security-suite-bootstrap-code";

    /// <summary>A setting of workspace scope that only the suite has, for the isolation seeder of workspace settings.</summary>
    public static readonly SettingKey<string> WorkspaceNote = new("security_suite.workspace_note", string.Empty, SettingScope.Workspace, "A note the isolation suite seeds.");

    private readonly List<HttpClient> _clients = [];

    private SecurityHost(WebApplication app, string database)
    {
        App = app;
        Database = database;
    }

    public WebApplication App { get; }

    public string Database { get; }

    /// <summary>Every route of the API with what it declares.</summary>
    public IReadOnlyList<EndpointSecurityMetadata> Routes => EndpointSecurityMetadata.Describe(((IEndpointRouteBuilder)App).DataSources);

    public IEnumerable<EndpointDataSource> DataSources => ((IEndpointRouteBuilder)App).DataSources;

    public static async Task<SecurityHost> StartAsync(PostgresFixture server, SecurityHostOptions? options = null)
    {
        options ??= new SecurityHostOptions();
        var cancellation = TestContext.Current.CancellationToken;
        var database = await server.CreateDatabaseAsync(cancellationToken: cancellation);
        await using (var infrastructure = new InfrastructureDbContext((DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>().UsePrismRagPostgres<InfrastructureDbContext>(database, MigrationsAssembly.Name).Options))
        {
            await infrastructure.Database.MigrateAsync(cancellation);
        }

        await using (var identity = ModuleContexts.Identity(database))
        {
            await identity.Database.MigrateAsync(cancellation);
        }

        await using (var platform = ModuleContexts.Platform(database))
        {
            await platform.Database.MigrateAsync(cancellation);
        }

        await using (var models = ModuleContexts.Models(database))
        {
            await models.Database.MigrateAsync(cancellation);
        }

        await using (var knowledge = ModuleContexts.Knowledge(database))
        {
            await knowledge.Database.MigrateAsync(cancellation);
        }

        await using (var ai = ModuleContexts.AiRuntime(database))
        {
            await ai.Database.MigrateAsync(cancellation);
        }

        await using (var ingestion = ModuleContexts.Ingestion(database))
        {
            await ingestion.Database.MigrateAsync(cancellation);
        }

        await using (var conversations = ModuleContexts.Conversations(database))
        {
            await conversations.Database.MigrateAsync(cancellation);
        }

        await using (var agents = ModuleContexts.Agents(database))
        {
            await agents.Database.MigrateAsync(cancellation);
        }

        await using (var compilation = ModuleContexts.Compilation(database))
        {
            await compilation.Database.MigrateAsync(cancellation);
        }

        await using (var memory = ModuleContexts.Memory(database))
        {
            await memory.Database.MigrateAsync(cancellation);
        }

        await using (var retrieval = ModuleContexts.Retrieval(database))
        {
            await retrieval.Database.MigrateAsync(cancellation);
        }

        await using (var connectors = ModuleContexts.Connectors(database))
        {
            await connectors.Database.MigrateAsync(cancellation);
        }

        await using (var channels = ModuleContexts.Channels(database))
        {
            await channels.Database.MigrateAsync(cancellation);
        }

        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(cancellation);
            await using var record = new NpgsqlCommand("INSERT INTO schema_info VALUES ('relational', @version, now())", connection);
            record.Parameters.AddWithValue("version", RelationalSchema.Current.ToString());
            await record.ExecuteNonQueryAsync(cancellation);
            foreach (var statement in options.Schema)
            {
                await using var schema = new NpgsqlCommand(statement, connection);
                await schema.ExecuteNonQueryAsync(cancellation);
            }
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test", WebRootPath = options.WebRoot });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(InMemoryPlugin.Settings);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:prismrag"] = database,
            ["PrismRag:Identity:Registration"] = "Open",
            ["PrismRag:Identity:BootstrapCode"] = BootstrapCode,

            // The optional protocol adapters (WP-10.6), so that the suites cover their routes as the other surfaces.
            ["PrismRag:Plugins:Load:Enabled:7"] = PrismRag.Adapters.A2A.A2AAdapterPlugin.PluginId,
            ["PrismRag:Plugins:Load:Enabled:8"] = PrismRag.Adapters.AgUi.AgUiAdapterPlugin.PluginId,
            ["PrismRag:Plugins:Load:Enabled:9"] = PrismRag.Adapters.Declarative.DeclarativeAdapterPlugin.PluginId,
            ["PrismRag:Adapters:Responses:Enabled"] = "true",
        });
        builder.Configuration.AddInMemoryCollection(options.Settings.ToDictionary(setting => setting.Key, setting => setting.Value?.Replace(SecurityHostOptions.DatabasePlaceholder, database, StringComparison.Ordinal)));
        builder.AddPrismRagApi(PluginCatalog.FromAssemblies([typeof(InMemoryPlugin).Assembly, typeof(PrismRag.Adapters.A2A.A2AAdapterPlugin).Assembly, typeof(PrismRag.Adapters.AgUi.AgUiAdapterPlugin).Assembly, typeof(PrismRag.Adapters.Declarative.DeclarativeAdapterPlugin).Assembly, .. options.Plugins]));
        builder.Services.AddSetting(WorkspaceNote);
        options.Services?.Invoke(builder.Services);
        var app = builder.Build();
        options.Endpoints?.Invoke(app);
        app.UsePrismRagApi();
        await app.StartAsync(cancellation);

        // The suites sign many users in from one address: the limits are raised as an operator would, at run time.
        var settings = app.Services.GetRequiredService<ISettings>();
        foreach (var limit in new[] { ApiSettings.AuthenticationPerMinute, ApiSettings.ManagementPerMinute, ApiSettings.InferencePerMinute })
        {
            var raised = await settings.SetAsync(limit, 1_000_000, null, cancellation);
            raised.IsSuccess.Should().BeTrue(raised.IsFailure ? $"{raised.Error.Code}: {raised.Error.Message}" : string.Empty);
        }
        return new SecurityHost(app, database);
    }

    /// <summary>The first column of the first row of a query, run as the database's owner, past row-level security.</summary>
    public async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    /// <summary>The personal workspace of a caller who has no other.</summary>
    public static async Task<WorkspaceId> PersonalWorkspaceAsync(Caller caller) =>
        (await ReadAsync<List<WorkspaceResponse>>(await caller.SendAsync(HttpMethod.Get, "/api/v1/workspaces"))).Single().Id;

    /// <summary>The workspace of a caller's of the name given.</summary>
    public static async Task<WorkspaceId> PersonalWorkspaceOfAsync(Caller caller, string name) =>
        (await ReadAsync<List<WorkspaceResponse>>(await caller.SendAsync(HttpMethod.Get, "/api/v1/workspaces"))).First(workspace => workspace.Name == name).Id;

    /// <summary>A caller without a credential.</summary>
    public async Task<Caller> AnonymousAsync()
    {
        var caller = NewCaller("anonymous");
        await caller.RefreshAntiforgeryAsync();
        return caller;
    }

    /// <summary>Creates the platform administrator with the bootstrap code and signs in; only while no user exists.</summary>
    public async Task<Caller> AdministratorAsync()
    {
        var caller = NewCaller("administrator");
        caller.Email = $"administrator-{IdFactory.System.NewGuid():N}@example.com";
        await caller.RefreshAntiforgeryAsync();
        (await caller.SendAsync(HttpMethod.Post, "/api/v1/auth/bootstrap", new BootstrapRequest(BootstrapCode, caller.Email, Password, "Administrator"))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await caller.SendAsync(HttpMethod.Post, "/api/v1/auth/sign-in", new SignInRequest(caller.Email, Password))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await caller.RefreshAntiforgeryAsync();
        caller.User = (await ReadAsync<ProfileResponse>(await caller.SendAsync(HttpMethod.Get, "/api/v1/me"))).Id;
        return caller;
    }

    /// <summary>Registers an account and signs it in; its personal workspace exists when this returns.</summary>
    public async Task<Caller> SignUpAsync(string name)
    {
        var caller = NewCaller(name);
        caller.Email = $"{name}-{IdFactory.System.NewGuid():N}@example.com";
        await caller.RefreshAntiforgeryAsync();
        (await caller.SendAsync(HttpMethod.Post, "/api/v1/auth/register", new RegisterRequest(caller.Email, Password, name))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await caller.SendAsync(HttpMethod.Post, "/api/v1/auth/sign-in", new SignInRequest(caller.Email, Password))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await caller.RefreshAntiforgeryAsync();
        caller.User = (await ReadAsync<ProfileResponse>(await caller.SendAsync(HttpMethod.Get, "/api/v1/me"))).Id;
        await Eventually.BecomesTrueAsync(
            async () => (await ReadAsync<List<WorkspaceResponse>>(await caller.SendAsync(HttpMethod.Get, "/api/v1/workspaces"))).Count == 1,
            "the personal workspace follows from the registration event",
            cancellationToken: TestContext.Current.CancellationToken);
        return caller;
    }

    /// <summary>A workspace of the owner's, with the members given joined in their roles.</summary>
    public static async Task<WorkspaceId> TeamAsync(Caller owner, string name, params (Caller Member, string Role)[] members)
    {
        var team = (await ReadAsync<WorkspaceResponse>(await owner.SendAsync(HttpMethod.Post, "/api/v1/workspaces", new CreateWorkspaceRequest(name)))).Id;
        foreach (var (member, role) in members)
        {
            var invitation = await ReadAsync<InvitationResponse>(await owner.SendAsync(HttpMethod.Post, $"/api/v1/workspaces/{team}/invitations", new InviteMemberRequest(member.Email, role)));
            var token = Uri.UnescapeDataString(invitation.Link!.Split("token=")[1]);
            (await member.SendAsync(HttpMethod.Post, $"/api/v1/invitations/{Uri.EscapeDataString(token)}/accept")).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        return team;
    }

    /// <summary>A pending invitation of the workspace, to name in routes.</summary>
    public static async Task<Guid> PendingInvitationAsync(Caller owner, WorkspaceId workspace) =>
        (await ReadAsync<InvitationResponse>(await owner.SendAsync(HttpMethod.Post, $"/api/v1/workspaces/{workspace}/invitations", new InviteMemberRequest($"pending-{IdFactory.System.NewGuid():N}@example.com")))).Id;

    /// <summary>A client with a key the user makes in the workspace with the scopes given.</summary>
    public async Task<Caller> KeyAsync(Caller user, WorkspaceId workspace, params string[] scopes)
    {
        var created = await ReadAsync<CreatedApiKeyResponse>(await user.SendAsync(HttpMethod.Post, "/api/v1/api-keys", new CreateApiKeyRequest("matrix", scopes), workspace));
        var client = App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer {created.Secret}");
        _clients.Add(client);
        return new Caller(client, $"{user.Name}'s key with {string.Join(" ", scopes)}") { User = user.User };
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.IsSuccessStatusCode.Should().BeTrue($"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web)!;
    }

    public static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            return null;
        }

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        try
        {
            using var document = body.Length > 0 ? JsonDocument.Parse(body) : null;
            // A problem document carries its code at the root; the OpenAI-compatible API, in its error object; the
            // external retrieval API, as the number of its contract, which names a refused credential 1002 and a
            // knowledge that does not exist, or that the caller may not read, 2001.
            return document?.RootElement is not { ValueKind: JsonValueKind.Object } root ? null
                : root.TryGetProperty("code", out var code) ? code.GetString()
                : root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var openAI) && openAI.ValueKind == JsonValueKind.String ? openAI.GetString()
                : root.TryGetProperty("error_code", out var external) && external.ValueKind == JsonValueKind.Number ? external.GetInt32() switch
                {
                    1002 when response.StatusCode == HttpStatusCode.Forbidden => PermissionErrorCodes.Forbidden,
                    2001 => PermissionErrorCodes.NotFound,
                    var other => $"external.{other}",
                }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        await App.DisposeAsync();
        using var connection = new NpgsqlConnection(Database);
        NpgsqlConnection.ClearPool(connection);
    }

    private Caller NewCaller(string name)
    {
        var client = App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        _clients.Add(client);
        return new Caller(client, name);
    }
}
