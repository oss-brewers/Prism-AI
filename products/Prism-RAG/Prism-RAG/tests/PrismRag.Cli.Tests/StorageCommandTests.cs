using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Cli.Tests;

/// <summary>
/// <c>admin storage migrate</c> (WP-9.6) against the API host on a test server, from its in-memory blob store into the
/// file-system store: the blobs are copied and verified, a migration started again skips them, and a store that is not
/// another enabled one is refused with the API's code.
/// </summary>
[Trait("Category", "Component")]
[Collection(CliDatabaseCollection.Name)]
public sealed class StorageCommandTests(PostgresFixture server)
{
    private const string Email = "keeper@example.com";

    [Fact]
    public async Task A_migration__copies_every_blob_once__skips_them_when_started_again__and_refuses_a_store_that_is_not_another()
    {
        var target = Directory.CreateTempSubdirectory("prismrag-cli-storage-");
        try
        {
            await using var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
            {
                Settings = new Dictionary<string, string?>
                {
                    // The migration is a job of the ingestion queue.
                    ["Prism:Rag:Host:Roles"] = "ingestion",
                    ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "1",
                    ["Prism:Rag:Plugins:Load:Enabled:1"] = "storage.filesystem",
                    ["Prism:Rag:Plugins:Catalogue:storage.filesystem:Root"] = target.FullName,
                    ["Prism:Rag:Plugins:Catalogue:storage.filesystem:FsyncOnWrite"] = "false",
                },
                Plugins = [typeof(PrismRag.Plugins.Storage.FileSystem.StorageFileSystemPlugin).Assembly],
            }, TestContext.Current.CancellationToken);
            SearchCommands.PollInterval = TimeSpan.FromMilliseconds(100);
            using var cli = new CliRunner(host.CreateHandler);
            var address = host.Address.ToString().TrimEnd('/');
            (await cli.RunAsync($"admin bootstrap --server {address} --code {ApiTestHost.BootstrapCode} --email {Email} --display-name Keeper --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);
            (await cli.RunAsync($"auth login --email {Email} --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);

            // A workspace's file and a platform file: the migration walks both roots of the store.
            var blobs = host.App.Services.GetRequiredService<IBlobStore>();
            await blobs.PutAsync(BlobKey.Temporary(WorkspaceId.New(), "policy.txt"), new MemoryStream("Every expense needs a receipt."u8.ToArray()), new BlobPutOptions { ContentType = "text/plain" }, TestContext.Current.CancellationToken);
            await blobs.PutAsync(BlobKey.ModelPack("c-balanced", "manifest.json"), new MemoryStream("{}"u8.ToArray()), null, TestContext.Current.CancellationToken);

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            limit.CancelAfter(TimeSpan.FromMinutes(2));
            var first = await cli.RunAsync("admin storage migrate --target filesystem --wait -o json").WaitAsync(limit.Token);
            var again = await cli.RunAsync("admin storage migrate --target filesystem --wait -o json");
            var unknown = await cli.RunAsync("admin storage migrate --target nowhere");
            var same = await cli.RunAsync("admin storage migrate --target memory --wait");

            first.ExitCode.Should().Be(0, first.Error);
            using (var result = JsonDocument.Parse(first.Output))
            {
                result.RootElement.GetProperty("source").GetString().Should().Be("memory");
                result.RootElement.GetProperty("target").GetString().Should().Be("filesystem");
                result.RootElement.GetProperty("copied").GetInt64().Should().Be(2);
                result.RootElement.GetProperty("skipped").GetInt64().Should().Be(0);
                using var second = JsonDocument.Parse(again.Output);
                second.RootElement.GetProperty("copied").GetInt64().Should().Be(0, "a migration started again carries on where the last one was");
                second.RootElement.GetProperty("skipped").GetInt64().Should().Be(result.RootElement.GetProperty("copied").GetInt64());
            }

            Directory.EnumerateFiles(target.FullName, "*", SearchOption.AllDirectories).Should().NotBeEmpty();
            first.Error.Should().Contain("blobs copied");
            unknown.ExitCode.Should().Be(1);
            unknown.Error.Should().Contain("storage.unknown_target");
            same.ExitCode.Should().Be(1);
            same.Error.Should().Contain("storage.same_store");
        }
        finally
        {
            target.Delete(recursive: true);
        }
    }
}
