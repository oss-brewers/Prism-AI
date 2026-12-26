using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Ingestion.Application;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Ingestion.Tests;

[Trait("Category", "Integration")]
public sealed class FairnessTests
{
    [Fact]
    public async Task Two_workspaces_submitting_together__both_make_progress_on_the_postgresql_queue()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var server = await IngestionServer.ServerAsync();
        var database = await server.CreateDatabaseAsync(cancellationToken: cancellation);
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(cancellation);
            foreach (var script in QueuePostgresSchema.Schema.Scripts)
            {
                await using var command = new NpgsqlCommand(script.Sql, connection);
                await command.ExecuteNonQueryAsync(cancellation);
            }
        }

        var settings = new Dictionary<string, string?>(InMemoryPlugin.Settings, StringComparer.Ordinal)
        {
            ["ConnectionStrings:prismrag"] = database,
            ["Prism:Rag:Plugins:Load:Enabled:1"] = "queue.postgres",
            ["Prism:Rag:Plugins:JobQueue:Provider"] = "postgres",
            ["Prism:Rag:Plugins:JobQueue:Options:ConnectionString"] = database,
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPrismRagPersistence(configuration, checkSchemaVersion: false);
        services.AddPrismRagPlugins(configuration, new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Development", ApplicationName = "tests", ContentRootPath = AppContext.BaseDirectory }, PluginCatalog.FromAssemblies(typeof(InMemoryPlugin).Assembly, typeof(QueuePostgresSchema).Assembly));
        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<IJobQueue>();
        var busy = WorkspaceId.New();
        var newcomer = WorkspaceId.New();

        // One workspace submits a backlog, then another submits one document.
        for (var index = 0; index < 10; index++)
        {
            await queue.EnqueueAsync(IngestionJob.Envelope(busy, Guid.CreateVersion7(), IdFactory.System), null, cancellation);
        }

        await queue.EnqueueAsync(IngestionJob.Envelope(newcomer, Guid.CreateVersion7(), IdFactory.System), null, cancellation);
        var leased = new List<WorkspaceId>();
        for (var slot = 0; slot < 3; slot++)
        {
            leased.AddRange((await queue.LeaseAsync(new LeaseRequest(IngestionJob.Queue, 1, TimeSpan.FromMinutes(1)), cancellation)).Select(job => job.Job.Workspace!.Value));
        }

        leased.Should().HaveCount(3);
        leased.Should().Contain(newcomer, "the newcomer's job is leased before the backlog is worked off");
        leased.Should().Contain(busy);
    }
}
