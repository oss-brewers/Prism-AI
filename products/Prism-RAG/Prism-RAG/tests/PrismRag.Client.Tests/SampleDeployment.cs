using System.Diagnostics;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Client.Tests;

/// <summary>
/// A deployment that programs outside this process reach, for the quick-start samples and the packed clients: the API
/// host on a port of this machine, ingesting with the shipped text parsers and chunkers, embedding with the scripted
/// provider and answering with scripted chat clients; an administrator, an API key for a program, and a dataset the
/// samples upload to, retrieve from and ask answers of.
/// </summary>
public sealed class SampleDeployment : IAsyncDisposable
{
    private const string Email = "samples@example.com";

    private readonly PostgresFixture _server;

    private SampleDeployment(PostgresFixture server, ApiTestHost host, ScriptedCompletions script, string key, string dataset)
    {
        _server = server;
        Host = host;
        Script = script;
        Key = key;
        Dataset = dataset;
    }

    public ApiTestHost Host { get; }

    public ScriptedCompletions Script { get; }

    /// <summary>The API key of the program, with the scopes the samples use.</summary>
    public string Key { get; }

    public string Dataset { get; }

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
                ["Prism:Rag:Host:Roles"] = "ingestion",
                ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "2",
                ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                ["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
            },
            Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly],
            Configure = script.Configure,
        }, cancellationToken);

        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.Identities.Handler(host.Identities.Register(Email, platformAdmin: true), host.CreateHandler()) });

        var dataset = (await client.V1.Datasets.PostAsync(new CreateDatasetRequest { Name = "Policies" }, cancellationToken: cancellationToken))!.Id!;
        var key = await client.V1.ApiKeys.PostAsync(new CreateApiKeyRequest { Name = "samples", Scopes = ["datasets:write"] }, cancellationToken: cancellationToken);
        return new SampleDeployment(server, host, script, key!.Secret!, dataset);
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
        ["PRISM_RAG_URL"] = Host.Address.ToString().TrimEnd('/'),
        ["PRISM_RAG_API_KEY"] = Key,
        ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "true",
        ["DOTNET_NOLOGO"] = "true",
    };

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await _server.DisposeAsync();
    }
}
