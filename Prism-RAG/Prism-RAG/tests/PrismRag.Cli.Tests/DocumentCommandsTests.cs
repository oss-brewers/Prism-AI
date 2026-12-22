using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Cli.Tests;

/// <summary>
/// The dataset, document and chunk commands against the API host on a test server that runs ingestion with the shipped
/// text parsers and chunkers: a dataset is created, a file uploaded and followed to its end, and its chunks listed.
/// </summary>
[Trait("Category", "Component")]
[Collection(CliDatabaseCollection.Name)]
public sealed class DocumentCommandsTests(PostgresFixture server)
{
    private const string Email = "librarian@example.com";

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    private static async Task<ApiTestHost> StartAsync(PostgresFixture server) =>
        await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["PrismRag:Host:Roles"] = "ingestion",
                ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
            },
            Plugins = [typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly],
        }, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Dataset_create__then_document_upload_wait__then_chunk_list_returns_its_chunks()
    {
        await using var host = await StartAsync(server);
        using var cli = new CliRunner(host.CreateHandler);
        var address = host.Address.ToString().TrimEnd('/');
        (await cli.RunAsync($"admin bootstrap --server {address} --code {ApiTestHost.BootstrapCode} --email {Email} --display-name Librarian --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);
        (await cli.RunAsync($"auth login --email {Email} --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);

        // The scripted provider's embedding model as the personal workspace's default, through the .NET client.
        using (var session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler() }))
        {
            await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
            using var instance = await session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, TestContext.Current.CancellationToken);
            instance.EnsureSuccessStatusCode();
            using var defaults = await session.Http.PutAsJsonAsync(new Uri("api/v1/default-models/embedding", UriKind.Relative), new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" }, TestContext.Current.CancellationToken);
            defaults.EnsureSuccessStatusCode();
        }

        var created = Json(await cli.RunAsync("dataset create --name Handbook --description Policies -o json"));
        var dataset = created.GetProperty("id").GetString()!;
        Json(await cli.RunAsync("dataset list -o json")).EnumerateArray().Should().ContainSingle().Which.GetProperty("name").GetString().Should().Be("Handbook");
        (await cli.RunAsync("dataset get handbook")).Output.Should().Contain("Handbook").And.Contain("general");
        Json(await cli.RunAsync("dataset update Handbook --name Staff-handbook -o json")).GetProperty("name").GetString().Should().Be("Staff-handbook");

        var folder = Directory.CreateTempSubdirectory("prismrag-cli-files-");
        try
        {
            var file = Path.Combine(folder.FullName, "leave.txt");
            await File.WriteAllTextAsync(file, "Annual leave is twenty-five days.\n\nCarry-over is five days at most.", TestContext.Current.CancellationToken);

            var upload = await cli.RunAsync($"document upload Staff-handbook {file} --wait --timeout 00:01:30 -o json");
            var uploaded = Json(upload).EnumerateArray().Should().ContainSingle().Which;
            upload.Error.Should().Contain("leave.txt: succeeded", "the wait tells each change of state");
            var document = uploaded.GetProperty("id").GetString()!;
            uploaded.GetProperty("status").GetString().Should().Be("succeeded");

            var chunks = Json(await cli.RunAsync($"chunk list {dataset} {document} -o json")).EnumerateArray().ToList();
            chunks.Should().NotBeEmpty();
            string.Concat(chunks.Select(chunk => chunk.GetProperty("text").GetString())).Should().Contain("twenty-five days");
            (await cli.RunAsync($"chunk list {dataset} {document} --search CARRY-OVER")).Output.Should().Contain("Carry-over");
            Json(await cli.RunAsync($"dataset stats {dataset} -o json")).GetProperty("chunks").GetInt64().Should().Be(chunks.Count);
            (await cli.RunAsync($"document status {dataset} {document}")).Output.Should().Contain("leave.txt: succeeded");
            (await cli.RunAsync($"document list {dataset} --status succeeded")).Output.Should().Contain("leave.txt");

            var copy = Path.Combine(folder.FullName, "copy.txt");
            (await cli.RunAsync($"document download {dataset} {document} --out {copy}")).ExitCode.Should().Be(0);
            (await File.ReadAllTextAsync(copy, TestContext.Current.CancellationToken)).Should().StartWith("Annual leave");

            (await cli.RunAsync($"document parse {dataset} {document}")).ExitCode.Should().Be(0);
            (await cli.RunAsync($"document cancel {dataset} {document}")).ExitCode.Should().Be(0);
            (await cli.RunAsync("dataset list")).Output.Should().Contain("Staff-handbook");
            var noChange = await cli.RunAsync("dataset update Staff-handbook");
            noChange.ExitCode.Should().Be(2);
            noChange.Error.Should().Contain("Give --name or --description.");
            (await cli.RunAsync($"document upload {dataset} {Path.Combine(folder.FullName, "missing.txt")}")).ExitCode.Should().Be(2);
            var second = Path.Combine(folder.FullName, "travel.txt");
            await File.WriteAllTextAsync(second, "Travel is booked through the desk.", TestContext.Current.CancellationToken);
            (await cli.RunAsync($"document upload {dataset} {second}")).Output.Should().Contain("travel.txt").And.Contain("pending");
            var third = Path.Combine(folder.FullName, "pay.txt");
            await File.WriteAllTextAsync(third, "Pay day is the last working day of the month.", TestContext.Current.CancellationToken);
            var late = await cli.RunAsync($"document upload {dataset} {third} --wait --timeout 00:00:00");
            late.ExitCode.Should().Be(1);
            late.Error.Should().Contain("had not finished");
            var missingDownload = await cli.RunAsync($"document download {dataset} doc_missing --out {Path.Combine(folder.FullName, "none.txt")}");
            missingDownload.ExitCode.Should().Be(1);
            (await cli.RunAsync($"document delete {dataset} {document}")).ExitCode.Should().Be(2, "a delete without a person asks for --yes");
            (await cli.RunAsync($"document delete {dataset} {document} --yes")).ExitCode.Should().Be(0);
            (await cli.RunAsync($"document status {dataset} {document}")).ExitCode.Should().Be(1);
            (await cli.RunAsync("dataset get Elsewhere")).Error.Should().Contain("There is no dataset 'Elsewhere'");

            // The upload left unfinished above may still be running when the dataset goes; under load the delete is tried again until it is let through.
            await Eventually.BecomesTrueAsync(
                async () => (await cli.RunAsync($"dataset delete {dataset} --yes")).ExitCode == 0,
                "the dataset is deleted",
                TimeSpan.FromMinutes(1),
                TestContext.Current.CancellationToken);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
