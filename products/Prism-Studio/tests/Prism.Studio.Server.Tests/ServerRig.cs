using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Apps.Streams;
using Prism.Studio.Artefacts;
using Prism.Studio.Catalogue;
using Prism.Studio.Channels;
using Prism.Studio.Design.Designs;
using Prism.Studio.Identity;
using Prism.Studio.Kernel;
using Prism.Studio.Operate;
using Prism.Studio.Planes;
using Prism.Studio.Publishing;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using StudioApp = Prism.Studio.Apps.Domain.App;

namespace Prism.Studio.Server.Tests;

[CollectionDefinition(PostgreSqlCollection.Name)]
public sealed class PostgreSqlDefinition : ICollectionFixture<PostgreSqlFixture>;

/// <summary>Studio's server in a test host: Studio's stores on a migrated database, the fake agent plane, the Apps, Workspaces and Operate
/// modules, and development keys for a builder, a viewer, an admin, a key and a key of another workspace.</summary>
public sealed class ServerRig : IAsyncDisposable
{
    public const string Builder = "dev-builder-0123456789abcdef", Viewer = "dev-viewer-0123456789abcdef", Admin = "dev-admin-0123456789abcdef",
        Key = "dev-key-0123456789abcdefghij", OtherKey = "dev-other-0123456789abcdefgh", Finance = "dev-finance-0123456789abcdef",
        OwnerKey = "dev-owner-0123456789abcdefgh", GlobexAdmin = "dev-globex-admin-0123456789ab";

    public static readonly WorkspaceId Acme = new("acme");

    private ServerRig(WebApplication app, string owner)
    {
        App = app;
        Owner = owner;
        Client = app.GetTestClient();
    }

    public WebApplication App { get; }

    /// <summary>The application role's connection to the rig's database.</summary>
    public string Connection { get; private init; } = string.Empty;

    /// <summary>A new host on the same database, as after the first was killed: what was acknowledged must be read back (T5.6).</summary>
    public async Task<ServerRig> ReopenAsync(Action<IServiceCollection>? configure = null)
    {
        var app = Build(Connection, null, null, configure: configure);
        await app.StartAsync();
        return new ServerRig(app, Owner) { Connection = Connection };
    }

    public string Owner { get; }

    public HttpClient Client { get; }

    public FakeAgentPlane Agents => (FakeAgentPlane)App.Services.GetRequiredService<IAgentPlane>();

    /// <summary>Everything the host logged.</summary>
    public string Logs => App.Services.GetRequiredService<LogCapture>().Text;

    /// <summary>The identifier of an app of acme, by its slug.</summary>
    public async Task<Guid> AppIdAsync(string slug) => (await App.Services.GetRequiredService<IAppStore>().FindBySlugAsync(Acme, slug, CancellationToken.None))!.Id;

    public static WebApplication Build(string connection, StreamLimits? limits = null, Workspaces.Policy.DeploymentPolicy? policy = null, bool ephemeralKeys = false,
        Action<IServiceCollection>? configure = null, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        if (settings is not null)
        {
            builder.Configuration.AddInMemoryCollection(settings);
        }

        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var capture = new LogCapture();
        builder.Logging.AddProvider(capture).SetMinimumLevel(LogLevel.Trace);
        builder.Services.AddSingleton(capture);
        var config = new Dictionary<string, string?>
        {
            ["Prism:Studio:Development:Keys:0:Key"] = Builder,
            ["Prism:Studio:Development:Keys:0:Workspace"] = "acme",
            ["Prism:Studio:Development:Keys:0:Subject"] = "user:ana",
            ["Prism:Studio:Development:Keys:0:Role"] = "Builder",
            ["Prism:Studio:Development:Keys:1:Key"] = Viewer,
            ["Prism:Studio:Development:Keys:1:Workspace"] = "acme",
            ["Prism:Studio:Development:Keys:1:Subject"] = "user:vic",
            ["Prism:Studio:Development:Keys:1:Role"] = "Viewer",
            ["Prism:Studio:Development:Keys:2:Key"] = Admin,
            ["Prism:Studio:Development:Keys:2:Workspace"] = "acme",
            ["Prism:Studio:Development:Keys:2:Subject"] = "user:ada",
            ["Prism:Studio:Development:Keys:2:Role"] = "Admin",
            ["Prism:Studio:Development:Keys:3:Key"] = Key,
            ["Prism:Studio:Development:Keys:3:Workspace"] = "acme",
            ["Prism:Studio:Development:Keys:3:Kind"] = "Key",
            ["Prism:Studio:Development:Keys:3:Subject"] = "dev-1",
            ["Prism:Studio:Development:Keys:4:Key"] = OtherKey,
            ["Prism:Studio:Development:Keys:4:Workspace"] = "globex",
            ["Prism:Studio:Development:Keys:4:Kind"] = "Key",
            ["Prism:Studio:Development:Keys:5:Key"] = Finance,
            ["Prism:Studio:Development:Keys:5:Workspace"] = "acme",
            ["Prism:Studio:Development:Keys:5:Subject"] = "user:dana",
            ["Prism:Studio:Development:Keys:5:Role"] = "Viewer",
            ["Prism:Studio:Development:Keys:5:Groups"] = "finance",
            ["Prism:Studio:Development:Keys:6:Key"] = OwnerKey,
            ["Prism:Studio:Development:Keys:6:Workspace"] = "acme",
            ["Prism:Studio:Development:Keys:6:Subject"] = "user:olu",
            ["Prism:Studio:Development:Keys:6:Role"] = "Owner",
            ["Prism:Studio:Development:Keys:7:Key"] = GlobexAdmin,
            ["Prism:Studio:Development:Keys:7:Workspace"] = "globex",
            ["Prism:Studio:Development:Keys:7:Subject"] = "user:gil",
            ["Prism:Studio:Development:Keys:7:Role"] = "Admin",
        };
        var (keys, problems) = DevelopmentKeys.Read(new ConfigurationBuilder().AddInMemoryCollection(config).Build(), production: false);
        problems.Should().BeEmpty();
        var services = builder.Services;
        services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
        services.AddPrismStudioStores();
        services.AddPrismStudioWorkspaces(new StudioTenancyOptions(), keys, policy);
        services.AddSingleton<IAgentPlane>(new FakeAgentPlane()
            .AddAgent(new FakeAgent("support--plain", "v1") { Output = "It shipped." })
            .AddAgent(new FakeAgent("support--triage", "v1") { Question = "Which order?", Output = "Found it." })
            .AddAgent(new FakeAgent("support--refunds", "v1") { ApprovalAssignees = ["group:finance"], Output = "Refunded." }));
        if (limits is not null)
        {
            services.AddSingleton(limits);
        }

        services.AddPrismStudioApps();
        services.AddPrismStudioChannels();
        services.AddSingleton(new Prism.Studio.Infrastructure.Http.GuardedHttpClientFactory(new Prism.Studio.Infrastructure.Http.OutboundHttpOptions { AllowPrivateNetworks = true }));
        new Prism.Studio.Plugins.Channels.TelegramPlugin().Register(new Prism.Studio.Extensions.StudioPluginBuilder(services));
        services.AddPrismStudioServer();
        services.AddPrismStudioOperate();
        services.AddPrismStudioCatalogue();
        services.AddSingleton<Prism.Studio.Extensions.IToolSource, StubHttpToolSource>();
        services.AddPrismStudioDesign();
        services.AddPrismStudioPublishing();
        builder.Configuration["Prism:Studio:Identity:Registration"] = "Open";
        services.AddIdentityModule(builder.Configuration, builder.Environment);
        if (ephemeralKeys)
        {
            // Without a database (the API description's test), the key ring the cookie scheme reads is kept in memory.
            Microsoft.AspNetCore.DataProtection.DataProtectionBuilderExtensions.UseEphemeralDataProtectionProvider(services.AddDataProtection());
        }
        configure?.Invoke(services);
        var app = builder.Build();
        app.UsePrismStudioProblems();

        // As the host: sign-in before the workspace of a request (T4.2). The test server gives a request no address, which the sign-in throttle
        // counts by.
        app.Use((context, next) =>
        {
            context.Connection.RemoteIpAddress ??= System.Net.IPAddress.Parse("203.0.113.10");
            return next(context);
        });
        app.UseAuthentication();
        app.UsePrismStudioWorkspaces();
        app.MapPrismStudioServer();
        return app;
    }

    public static async Task<ServerRig> CreateAsync(PostgreSqlFixture postgres, StreamLimits? limits = null, Workspaces.Policy.DeploymentPolicy? policy = null,
        Action<IServiceCollection>? configure = null, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        var app = Build(connection, limits, policy, configure: configure, settings: settings);
        await app.StartAsync();
        var rig = new ServerRig(app, owner) { Connection = connection };
        await rig.WorkspaceAsync("active");
        foreach (var (slug, agent, access) in new[] { ("plain", "support--plain", AppAccess.Members), ("triage", "support--triage", AppAccess.Members),
                     ("refunds", "support--refunds", AppAccess.Members), ("keyed", "support--plain", AppAccess.Key) })
        {
            var made = StudioApp.Create(Guid.CreateVersion7(), Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Agent, slug, slug, AppKind.Api, Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;
            made.SetAccess(access, DateTimeOffset.UtcNow);
            made.PublishEntry(new AppEntry(ArtefactKind.Agent, agent, "v1"), DateTimeOffset.UtcNow);
            await app.Services.GetRequiredService<IAppStore>().AddAsync(made, CancellationToken.None);
        }

        return rig;
    }

    public async Task WorkspaceAsync(string state, string id = "acme")
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES (@id, @id, @s, gen_random_uuid(), now(), now()) ON CONFLICT (id) DO UPDATE SET state = EXCLUDED.state", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("s", state);
        await command.ExecuteNonQueryAsync();
    }

    public HttpRequestMessage Request(HttpMethod method, string path, string? key = Builder, object? body = null)
    {
        var request = new HttpRequestMessage(method, path.StartsWith('/') ? path : "/api/v1/workspaces/acme/" + path);
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    public async Task<(HttpResponseMessage Response, JsonElement Body)> SendAsync(HttpMethod method, string path, string? key = Builder, object? body = null)
    {
        var response = await Client.SendAsync(Request(method, path, key, body), TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length > 0 && text[0] is '{' or '[' ? JsonElement.Parse(text) : default);
    }

    /// <summary>A run with a link, started while the plane works.</summary>
    public async Task<string> LinkedRunAsync()
    {
        var failure = Agents.Failure;
        Agents.Failure = null;
        var (_, body) = await SendAsync(HttpMethod.Post, "apps/plain/runs", body: new { input = new { text = "x" } });
        Agents.Failure = failure;
        return body.GetProperty("run").GetProperty("id").GetString()!;
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
    }
}

/// <summary>Keeps every line the host logs, with its exception.</summary>
public sealed class LogCapture : ILoggerProvider
{
    private readonly System.Text.StringBuilder _text = new();

    public string Text
    {
        get
        {
            lock (_text)
            {
                return _text.ToString();
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose()
    {
    }

    private sealed class Logger(LogCapture owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner._text)
            {
                owner._text.AppendLine(formatter(state, exception)).AppendLine(exception?.ToString());
            }
        }
    }
}

/// <summary>The <c>http</c> tool source as the catalogue sees it in these tests: its schema, without calling anything. The runtime's own source is the
/// runtime role's (T8.2).</summary>
public sealed class StubHttpToolSource : Prism.Studio.Extensions.IToolSource
{
    public string Kind => "http";

    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""
        { "type": "object", "required": ["method", "url"], "properties": {
            "method": { "enum": ["GET", "POST", "PUT", "PATCH", "DELETE"] }, "url": { "type": "string", "pattern": "^https?://" } } }
        """);

    public ValueTask<Microsoft.Extensions.AI.AIFunction> CreateAsync(Prism.Studio.Plans.ToolPlan tool, Prism.Studio.Extensions.ToolActivation activation, CancellationToken ct) =>
        throw new NotSupportedException();

    public ValueTask<Prism.Studio.Extensions.ToolTestResult> TestAsync(Prism.Studio.Plans.ToolPlan tool, Prism.Studio.Extensions.ToolActivation activation, CancellationToken ct) =>
        ValueTask.FromResult(new Prism.Studio.Extensions.ToolTestResult(true, "stubbed") { Status = 200 });
}
