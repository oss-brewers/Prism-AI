using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Operations;
using PrismRag.Access.Contracts;
using PrismRag.Api;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Security.Tests;

[CollectionDefinition(Name)]
public sealed class SecurityDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Security database";
}

/// <summary>
/// A caller of the API: a user of the test identity provider, whose every request carries a token for the tenant it names
/// (their own when it names none); or a client with a bearer key; or nobody.
/// </summary>
internal sealed class Caller(HttpClient client, string name, TestIdentities? identities = null, TestUser? account = null)
{
    public string Name { get; } = name;

    public string User { get; set; } = account?.Id ?? string.Empty;

    public string Email { get; set; } = account?.Email ?? string.Empty;

    /// <summary>The identity provider the caller's tokens come from; none for a key or nobody.</summary>
    public TestIdentities? Identities { get; } = identities;

    /// <summary>The user the caller is; none for a key or nobody.</summary>
    public TestUser? Account { get; } = account;

    /// <summary>The tenants the caller made, by name.</summary>
    public Dictionary<string, TenantId> Tenants { get; } = new(StringComparer.Ordinal);

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, TenantId? workspace = null, string? ifMatch = null)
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
            request.Headers.Add(WorkspaceHeaders.TenantId, named.ToString());
        }

        if (Identities is not null && Account is not null && !client.DefaultRequestHeaders.Contains("Authorization"))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Identities.Token(Account, workspace?.ToString()));
        }

        // Answered once the headers arrive, so that a stream that never ends, such as the progress stream, answers too.
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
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
/// The API host as production builds it, on a test server, with the in-memory plugin and its own PostgreSQL database,
/// migrated as the migrator migrates it. It trusts the tokens of <see cref="TestIdentities"/>: the suites' users and their
/// tenants are made there, as an identity provider would make them (C3.4).
/// </summary>
internal sealed class SecurityHost : IAsyncDisposable
{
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

    /// <summary>The users the suites act as, with their tenants and roles.</summary>
    public TestIdentities Identities { get; } = new();

    /// <summary>Every route of the API with what it declares, under <see cref="EndpointSecurityMetadata.ApiPrefixes"/>.</summary>
    public IReadOnlyList<EndpointSecurityMetadata> Routes => EndpointSecurityMetadata.Describe(DataSources);

    public IEnumerable<EndpointDataSource> DataSources => ((IEndpointRouteBuilder)App).DataSources;

    /// <summary>
    /// An empty body of a content type the route accepts, for a route that accepts only others than JSON (a skill's zip or
    /// files): routing refuses another type with 415 before the route's permission is decided. Null for the rest.
    /// </summary>
    public HttpContent? BodyFor(EndpointSecurityMetadata route, string method)
    {
        ArgumentNullException.ThrowIfNull(route);
        var accepts = DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(endpoint => "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/') == route.Pattern
                && endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Contains(method, StringComparer.OrdinalIgnoreCase) != false)
            .Select(endpoint => endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IAcceptsMetadata>())
            .FirstOrDefault(metadata => metadata is not null);
        if (accepts is null || accepts.ContentTypes.Count == 0 || accepts.ContentTypes.Any(type => type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var content = new ByteArrayContent([]);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(accepts.ContentTypes[0]);
        return content;
    }

    public static async Task<SecurityHost> StartAsync(PostgresFixture server, SecurityHostOptions? options = null)
    {
        options ??= new SecurityHostOptions();
        var cancellation = TestContext.Current.CancellationToken;
        var database = await server.CreateDatabaseAsync(cancellationToken: cancellation);
        await using (var infrastructure = new InfrastructureDbContext((DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>().UsePrismRagPostgres<InfrastructureDbContext>(database, MigrationsAssembly.Name).Options))
        {
            await infrastructure.Database.MigrateAsync(cancellation);
        }

        await using (var access = ModuleContexts.Access(database))
        {
            await access.Database.MigrateAsync(cancellation);
        }

        await using (var platform = ModuleContexts.Platform(database))
        {
            await platform.Database.MigrateAsync(cancellation);
        }

        // The template and skill stores, which a dataset's template pins resolve against (C4.2), before the knowledge tables.
        await using (var templates = ModuleContexts.Templates(database))
        {
            await templates.Database.MigrateAsync(cancellation);
        }


        await using (var knowledge = ModuleContexts.Knowledge(database))
        {
            await knowledge.Database.MigrateAsync(cancellation);
        }


        await using (var ingestion = ModuleContexts.Ingestion(database))
        {
            await ingestion.Database.MigrateAsync(cancellation);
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
        });
        builder.Configuration.AddInMemoryCollection(TestIdentities.Settings);

        // The built-in chunkers, which every built-in ingestion template names: a template the suites publish extends one.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Prism:Rag:Plugins:Load:Enabled:19"] = "chunking.builtin" });
        builder.Configuration.AddInMemoryCollection(options.Settings.ToDictionary(setting => setting.Key, setting => setting.Value?.Replace(SecurityHostOptions.DatabasePlaceholder, database, StringComparison.Ordinal)));
        builder.AddPrismRagApi(PluginCatalog.FromAssemblies([typeof(InMemoryPlugin).Assembly, typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly, .. options.Plugins.Where(plugin => plugin != typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly)]));
        builder.Services.AddSetting(WorkspaceNote);
        options.Services?.Invoke(builder.Services);
        var app = builder.Build();
        options.Endpoints?.Invoke(app);
        app.UsePrismRagApi();
        await app.StartAsync(cancellation);

        // The suites send many requests from one address: the limits are raised as an operator would, at run time.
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

    /// <summary>The tenant of a caller's own.</summary>
    public static Task<TenantId> PersonalWorkspaceAsync(Caller caller) =>
        Task.FromResult(TenantId.Parse(caller.Account?.PersonalTenant ?? throw new InvalidOperationException($"{caller} is not a user.")));

    /// <summary>The tenant a caller made under the name given.</summary>
    public static Task<TenantId> PersonalWorkspaceOfAsync(Caller caller, string name) => Task.FromResult(caller.Tenants[name]);

    /// <summary>A caller without a credential.</summary>
    public Task<Caller> AnonymousAsync() => Task.FromResult(NewCaller("anonymous"));

    /// <summary>A user whose tokens say they administer the deployment.</summary>
    public Task<Caller> AdministratorAsync() =>
        Task.FromResult(NewCaller("administrator", Identities.Register($"administrator-{IdFactory.System.NewGuid():N}@example.com", platformAdmin: true)));

    /// <summary>A user of the identity provider, the owner of a tenant of their own.</summary>
    public Task<Caller> SignUpAsync(string name) => Task.FromResult(NewCaller(name, Identities.Register($"{name}-{IdFactory.System.NewGuid():N}@example.com")));

    /// <summary>A tenant of the owner's, with the members given in their roles.</summary>
    public static Task<TenantId> TeamAsync(Caller owner, string name, params (Caller Member, string Role)[] members)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var identities = owner.Identities ?? throw new InvalidOperationException($"{owner} is not a user.");
        var team = TenantId.Parse(identities.CreateTenant(owner.Account!));
        foreach (var (member, role) in members)
        {
            identities.Join(member.Account!, team.ToString(), role);
        }

        owner.Tenants[name] = team;
        return Task.FromResult(team);
    }

    /// <summary>A client with a key the user makes in the workspace with the scopes given.</summary>
    public async Task<Caller> KeyAsync(Caller user, TenantId workspace, params string[] scopes)
    {
        var created = await ReadAsync<CreatedApiKeyResponse>(await user.SendAsync(HttpMethod.Post, "/rag/v1/api-keys", new CreateApiKeyRequest("matrix", scopes), workspace));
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

    private Caller NewCaller(string name, TestUser? account = null)
    {
        var client = App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        _clients.Add(client);
        return new Caller(client, name, account is null ? null : Identities, account);
    }
}
