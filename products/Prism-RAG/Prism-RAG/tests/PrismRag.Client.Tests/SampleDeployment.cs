using System.Diagnostics;
using System.Net.Http.Json;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Client.Tests;

/// <summary>
/// A deployment that programs outside this process reach, for the quick-start samples and the packed clients: the API
/// host on a port of this machine, ingesting with the shipped text parsers and chunkers, embedding with the scripted
/// provider and answering with scripted chat clients; an administrator, an API key for a program, a dataset and an
/// assistant that answers from it.
/// </summary>
public sealed class SampleDeployment : IAsyncDisposable
{
    private const string Email = "samples@example.com";

    private readonly PostgresFixture _server;

    private SampleDeployment(PostgresFixture server, ApiTestHost host, ScriptedCompletions script, string key, string dataset, string assistant)
    {
        _server = server;
        Host = host;
        Script = script;
        Key = key;
        Dataset = dataset;
        Assistant = assistant;
    }

    public ApiTestHost Host { get; }

    public ScriptedCompletions Script { get; }

    /// <summary>The API key of the program, with the scopes the samples use.</summary>
    public string Key { get; }

    public string Dataset { get; }

    public string Assistant { get; }

    /// <summary>The solution's root folder, where the samples and the packed artifacts are.</summary>
    public static DirectoryInfo SolutionRoot { get; } = FindSolutionRoot();

    private static DirectoryInfo FindSolutionRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        return folder ?? throw new DirectoryNotFoundException("No PrismRag.slnx above " + AppContext.BaseDirectory);
    }

    public static async Task<SampleDeployment> StartAsync(CancellationToken cancellationToken)
    {
        var server = new PostgresFixture();
        await server.InitializeAsync();
        var script = new ScriptedCompletions();
        var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            OnPort = true,
            Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
            {
                ["PrismRag:Host:Roles"] = "ingestion",
                ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
            },
            Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly],
            Configure = script.Configure,
        }, cancellationToken);

        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler() });
        await client.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Samples" }, cancellationToken: cancellationToken);
        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellationToken);
        await SendAsync(client, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, cancellationToken);
        foreach (var (capability, model) in new[] { ("embedding", ScriptedModelProvider.EmbeddingModel), ("chat", ScriptedModelProvider.ChatModel) })
        {
            await SendAsync(client, HttpMethod.Put, $"api/v1/default-models/{capability}", new { model = $"{model}@main@{ScriptedModelProvider.ProviderId}" }, cancellationToken);
        }

        var dataset = (await client.V1.Datasets.PostAsync(new CreateDatasetRequest { Name = "Policies" }, cancellationToken: cancellationToken))!.Id!;
        var assistant = await SendAsync(client, HttpMethod.Post, "api/v1/assistants", new { name = "Policies", datasets = new[] { dataset } }, cancellationToken);
        var key = await client.V1.ApiKeys.PostAsync(new CreateApiKeyRequest { Name = "samples", Scopes = ["datasets:write", "chat:use"] }, cancellationToken: cancellationToken);
        return new SampleDeployment(server, host, script, key!.Secret!, dataset, assistant);
    }

    /// <summary>Runs a program to its end and answers its exit code and output; a program that outlives the timeout is killed.</summary>
    public static async Task<(int ExitCode, string Output, string Error)> RunAsync(string executable, IEnumerable<string> arguments, string workingDirectory, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{executable} did not start.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{executable} {string.Join(' ', start.ArgumentList)} did not end within {timeout}: {await output}{await error}");
        }

        return (process.ExitCode, await output, await error);
    }

    /// <summary>The environment the samples read: the deployment's address and the program's key.</summary>
    public IReadOnlyDictionary<string, string> SampleEnvironment => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["PRISMRAG_URL"] = Host.Address.ToString().TrimEnd('/'),
        ["PRISMRAG_API_KEY"] = Key,
        ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "true",
        ["DOTNET_NOLOGO"] = "true",
    };

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await _server.DisposeAsync();
    }

    private static async Task<string> SendAsync(PrismRagClient client, HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        response.IsSuccessStatusCode.Should().BeTrue(text);
        using var document = System.Text.Json.JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        return document.RootElement.TryGetProperty("id", out var id) ? id.GetString()! : string.Empty;
    }
}
