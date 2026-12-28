using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Chat;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Apps.Streams;
using Prism.Studio.Artefacts;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Plugins.Channels;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using StudioApp = Prism.Studio.Apps.Domain.App;

namespace Prism.Studio.Channels.Tests;

[CollectionDefinition(PostgreSqlCollection.Name)]
public sealed class PostgreSqlDefinition : ICollectionFixture<PostgreSqlFixture>;

/// <summary>The Channels module on a migrated database (T9.6): its store, its secrets through the Data Protection provider, the Apps module's runner
/// for channels with the run follower that writes each turn, the job queue and the inbox table, the fake agent plane, and the platforms of the fake
/// platforms' server.</summary>
public sealed class ChannelRig : IAsyncDisposable
{
    public static readonly WorkspaceId Acme = new("acme");

    private ChannelRig(NpgsqlDataSource data, string owner, FakePlatforms platforms)
    {
        Data = data;
        Owner = owner;
        Platforms = platforms;
        Source = new StudioDataSource(data);
        var time = TimeProvider.System;
        Apps = new PostgreSqlAppStore(Source);
        Sessions = new PostgreSqlSessionStore(Source, time);
        Links = new PostgreSqlRunLinkStore(Source, time);
        Jobs = new PostgreSqlJobQueue(Source, time);
        Runner = new AppRunner(Apps, Sessions, Links, new PostgreSqlRunIdempotency(Source, time), new PostgreSqlWorkspaceStates(Source), Agents, time);
        Components = new RunComponents(Agents, Links, new AgentsEventProjector());
        Follower = new RunFollower(Apps, Components, new RunTurnWriter(Sessions, Links, time, new AfterTurnQueue(Jobs)));
        Runs = new ChannelRuns(Apps, Sessions, Links, Runner, Components, new RunStreams(Components), time);
        Store = new ChannelStore(Source, time);
        var protectedStore = new ProtectedSecretStore(Source, new EphemeralDataProtectionProvider(), time);
        var services = new ServiceCollection().AddSingleton(protectedStore).BuildServiceProvider();
        Secrets = new ChannelSecrets(Source, [protectedStore], services);
        Catalog = new ChannelCatalog([new TelegramChannel(LocalClients.Local, time), new TelegramPollingChannel(LocalClients.Local, time), new SlackChannel(LocalClients.Local, time), new WhatsAppChannel(LocalClients.Local, time)]);
        Inbox = new PostgreSqlInbox(Source, time);
        Options = new ChannelOptions { PublicBaseUrl = new Uri("https://studio.example/"), MinimumInterval = TimeSpan.Zero, EditInterval = TimeSpan.Zero, Backoff = TimeSpan.FromMilliseconds(10) };
        Replier = new ChannelReplier(Options, time);
        Leases = new PostgreSqlLeaseStore(Source, time);
        Work = new ChannelWork(Store, Catalog, Secrets, Runs, Jobs, Leases, Replier, Options, time, NullLogger<ChannelWork>.Instance);
        Worker = new ChannelWorker(Jobs, Work, time, NullLogger<ChannelWorker>.Instance);
        Receiver = new ChannelWebhookReceiver(Store, Catalog, Secrets, Inbox, Jobs, time);
        Connections = new ChannelConnections(Store, Catalog, Secrets, Leases, Inbox, Jobs,
            new ChannelOptions { ConnectionBackoff = TimeSpan.FromMinutes(1) }, time, NullLogger<ChannelConnections>.Instance);
    }

    public NpgsqlDataSource Data { get; }

    public string Owner { get; }

    public FakePlatforms Platforms { get; }

    public StudioDataSource Source { get; }

    public PostgreSqlAppStore Apps { get; }

    public PostgreSqlSessionStore Sessions { get; }

    public PostgreSqlRunLinkStore Links { get; }

    public PostgreSqlJobQueue Jobs { get; }

    public FakeAgentPlane Agents { get; } = new FakeAgentPlane()
        .AddAgent(new FakeAgent("support--plain", "v1") { Output = "It shipped on Monday." })
        .AddAgent(new FakeAgent("support--triage", "v1") { Question = "Which order?", Output = "Found it." })
        .AddAgent(new FakeAgent("support--refunds", "v1") { ApprovalAssignees = ["group:finance"], Output = "Refunded." });

    public AppRunner Runner { get; }

    public RunComponents Components { get; }

    public RunFollower Follower { get; }

    public ChannelRuns Runs { get; }

    public ChannelStore Store { get; }

    public ChannelSecrets Secrets { get; }

    public ChannelCatalog Catalog { get; }

    public PostgreSqlInbox Inbox { get; }

    public ChannelOptions Options { get; }

    public ChannelReplier Replier { get; }

    public ChannelWork Work { get; }

    public ChannelWorker Worker { get; }

    public ChannelWebhookReceiver Receiver { get; }

    public ChannelConnections Connections { get; }

    public PostgreSqlLeaseStore Leases { get; }

    /// <summary>A second instance of the role, on the same database.</summary>
    public ChannelConnections SecondInstance() => new(Store, Catalog, Secrets, Leases, Inbox, Jobs, new ChannelOptions(), TimeProvider.System,
        NullLogger<ChannelConnections>.Instance);

    public static async Task<ChannelRig> CreateAsync(PostgreSqlFixture postgres)
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        var platforms = new FakePlatforms();
        await platforms.StartAsync();
        var rig = new ChannelRig(NpgsqlDataSource.Create(app), owner, platforms);
        await rig.ExecuteAsync("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now())");
        return rig;
    }

    /// <summary>A live app of kind channel over an agent.</summary>
    public async Task<StudioApp> ChannelAppAsync(string slug, string artefact = "support--plain")
    {
        var app = StudioApp.Create(Guid.CreateVersion7(), Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Agent, slug, slug, AppKind.Channel, Guid.CreateVersion7(),
            DateTimeOffset.UtcNow).Value!;
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, artefact, "v1"), DateTimeOffset.UtcNow);
        await Apps.AddAsync(app, CancellationToken.None);
        return app;
    }

    /// <summary>An enabled channel of an app on a platform, its settings pointed at the fake platforms and its secret settings in the secret store.</summary>
    public async Task<Channel> ChannelAsync(StudioApp app, string platform, string identity = ChannelModes.Visitor, string group = ChannelModes.Mention, string? token = null)
    {
        var id = Guid.CreateVersion7();
        var (settings, secrets) = platform switch
        {
            TelegramChannel.Id or TelegramChannel.PollingId => ((object)new { apiBaseUrl = Platforms.At("telegram") }, new Dictionary<string, string> { ["botToken"] = token ?? FakePlatforms.BotToken }),
            SlackChannel.Id => (new { apiBaseUrl = Platforms.At("slack/api") }, new Dictionary<string, string> { ["botToken"] = FakePlatforms.BotToken, ["signingSecret"] = SlackFixture.SigningSecret }),
            _ => (new { phoneNumberId = FakePlatforms.WhatsAppPhone, apiBaseUrl = Platforms.At("whatsapp") },
                new Dictionary<string, string> { ["accessToken"] = FakePlatforms.BotToken, ["appSecret"] = WhatsAppFixture.AppSecret, ["verifyToken"] = WhatsAppFixture.VerifyToken }),
        };
        await Secrets.WriteAsync(Acme, id, "user:ada", secrets, CancellationToken.None);
        var channel = new Channel(id, Acme, app.Id, platform, $"{platform}-{id:N}")
        {
            Settings = JsonSerializer.SerializeToElement(settings),
            SecretName = ChannelSecrets.NameOf(id),
            SecretSettings = [.. secrets.Keys],
            Identity = identity,
            GroupMode = group,
            CreatedBy = "user:ada",
        };
        (await Store.AddAsync(channel, CancellationToken.None)).Should().BeTrue();
        await Store.EnableAsync(Acme, id, true, CancellationToken.None);
        return (await Store.GetAsync(Acme, id, CancellationToken.None))!;
    }

    /// <summary>Runs the channels' queue until it is empty, following each run the Apps module started so that its session is released.</summary>
    public async Task DrainAsync()
    {
        for (var round = 0; round < 10; round++)
        {
            var taken = await Worker.RunOnceAsync(CancellationToken.None);
            foreach (var (run, app, session) in await OpenRunsAsync())
            {
                await Follower.FollowAsync(new FollowedRun(Acme, run, app, session), CancellationToken.None);
            }

            if (taken == 0)
            {
                return;
            }
        }
    }

    /// <summary>Makes every job of the channels' queue that waits available now.</summary>
    public Task WakeAsync() => ExecuteAsync("UPDATE prism_studio.jobs SET available_at = now() WHERE queue = 'channels' AND state = 'ready'");

    public async Task<IReadOnlyList<(RunId Run, Guid App, Guid? Session)>> OpenRunsAsync()
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT run_id, app_id, session_id FROM prism_studio.run_links WHERE final_status IS NULL", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var runs = new List<(RunId, Guid, Guid?)>();
        while (await reader.ReadAsync())
        {
            runs.Add((new RunId(reader.GetString(0)), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2)));
        }

        return runs;
    }

    public async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task<string?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Platforms.DisposeAsync();
        await Data.DisposeAsync();
    }
}
