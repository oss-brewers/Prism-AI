using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Security;
using PrismRag.Client;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Connectors.Tests;

/// <summary>One PostgreSQL container for the API hosts of this assembly.</summary>
internal static class ConnectorsServer
{
    private static readonly Lazy<Task<PostgresFixture>> _server = new(StartAsync);

    public static Task<PostgresFixture> ServerAsync() => _server.Value;

    private static async Task<PostgresFixture> StartAsync()
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}

/// <summary>
/// The API host with the kit's fake connector over a <see cref="FakeSourceProtocol"/>, the <c>connectors</c> and
/// <c>ingestion</c> queues served, the text parser, the built-in chunkers and analyser; an owner with a team workspace and
/// the scripted provider, whose embedding model the datasets use.
/// </summary>
public sealed class ConnectorsApiHost : IAsyncLifetime
{
    public const string Email = "connectors-owner@example.com";

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public FakeSourceProtocol Source { get; } = new() { BatchSize = 2 };

    public string Team { get; private set; } = string.Empty;

    public static string EmbeddingModel => $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}";

    public async ValueTask InitializeAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var server = await ConnectorsServer.ServerAsync();
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Plugins = [typeof(Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(Plugins.Chunking.ChunkingPlugin).Assembly, typeof(Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly],
            Settings = new Dictionary<string, string?>
            {
                ["PrismRag:Host:Roles"] = "ingestion",
                ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                ["PrismRag:Jobs:Queues:connectors:Concurrency"] = "2",
                ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["PrismRag:Plugins:Load:Enabled:3"] = "analysis.standard",
                ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.400",
            },
            Configure = builder => builder.Services.AddSingleton<IDataSourceConnector>(provider => new FakeConnector(Source, provider.GetRequiredService<ISecretStore>())),
        }, cancellation);

        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: cancellation);
        }

        using var owner = await SignedInAsync(Email);
        Team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Connectors team" }, cancellationToken: cancellation))!.Id!;
        owner.Workspace = Team;
        (await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey })).Status.Should().Be(HttpStatusCode.Created);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    public async Task<PrismRagClient> SignedInAsync(string email, string? workspace = null)
    {
        var client = Connect();
        await client.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        client.Workspace = workspace;
        return client;
    }

    public Task<PrismRagClient> OwnerAsync() => SignedInAsync(Email, Team);

    /// <summary>A user who joins the team workspace in the role given.</summary>
    public async Task<PrismRagClient> MemberAsync(string role, string? email = null)
    {
        email ??= $"member-{IdFactory.System.NewGuid():N}@example.com";
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Register.PostAsync(new Generated.RegisterRequest { Email = email, Password = ApiTestHost.Password, DisplayName = "Member" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using var owner = await OwnerAsync();
        var invitation = await owner.V1.Workspaces[Team].Invitations.PostAsync(new Generated.InviteMemberRequest { Email = email, Role = role }, cancellationToken: TestContext.Current.CancellationToken);
        var token = Uri.UnescapeDataString(invitation!.Link!.Split("token=")[1]);
        var member = await SignedInAsync(email);
        await member.V1.Invitations[token].Accept.PostAsync(cancellationToken: TestContext.Current.CancellationToken);
        member.Workspace = Team;
        return member;
    }

    /// <summary>Runs work with the host's services in the team workspace.</summary>
    public async Task InTeamAsync(Func<IServiceProvider, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using (WorkspaceScope.Begin(WorkspaceId.Parse(Team)))
        {
            await using var scope = Host.App.Services.CreateAsyncScope();
            await work(scope.ServiceProvider);
        }
    }

    /// <summary>A unique prefix of source item ids, so that each test's link sees only its own items.</summary>
    public static string Prefix() => $"t{IdFactory.System.NewGuid():N}/";

    /// <summary>Adds items with the prefix to the source, each with content that names it.</summary>
    public IReadOnlyList<string> Add(string prefix, int count)
    {
        var ids = Enumerable.Range(1, count).Select(index => $"{prefix}item-{index.ToString(CultureInfo.InvariantCulture)}").ToList();
        foreach (var id in ids)
        {
            Source.Add(id, $"The content of {id}.");
        }

        return ids;
    }

    public static async Task<string> DatasetAsync(PrismRagClient owner)
    {
        var (status, body) = await SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = $"Synced {IdFactory.System.NewGuid():N}", embeddingModel = EmbeddingModel });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    public static async Task<string> DataSourceAsync(PrismRagClient owner, object settings, object? credential = null)
    {
        var (status, body) = await SendAsync(owner, HttpMethod.Post, "api/v1/data-sources", new { name = "Fake", connectorId = FakeConnector.Id, settings, credential });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    public static async Task<string> LinkAsync(PrismRagClient owner, string source, string dataset, object? scope = null, bool autoParse = false)
    {
        var (status, body) = await SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links", new { dataset, scope, autoParse, schedule = "1d" });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    /// <summary>Waits until the link has as many finished runs as given, and answers the runs, newest first.</summary>
    public static Task<JsonElement> RunsAsync(PrismRagClient owner, string source, string link, int finished) =>
        WaitForAsync(owner, $"api/v1/data-sources/{source}/links/{link}/runs",
            runs => runs.EnumerateArray().Count(run => run.GetProperty("status").GetString() != "running") >= finished && runs.EnumerateArray().All(run => run.GetProperty("status").GetString() != "running"),
            $"{finished} runs of the link");

    /// <summary>The documents of a dataset.</summary>
    public static async Task<List<JsonElement>> DocumentsAsync(PrismRagClient owner, string dataset)
    {
        var (status, body) = await SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?limit=100");
        status.Should().Be(HttpStatusCode.OK, body.ToString());
        return [.. body.GetProperty("items").EnumerateArray()];
    }

    /// <summary>A value of the database, read as its owner, past row-level security.</summary>
    public async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Host.Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative))
        {
            Content = body switch
            {
                null => null,
                string json => new StringContent(json, Encoding.UTF8, "application/json"),
                _ => JsonContent.Create(body),
            },
        };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    /// <summary>Waits until the condition holds of what the path answers, and answers that.</summary>
    public static async Task<JsonElement> WaitForAsync(PrismRagClient client, string path, Func<JsonElement, bool> condition, string what)
    {
        var until = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(2);
        while (true)
        {
            var (status, body) = await SendAsync(client, HttpMethod.Get, path);
            status.Should().Be(HttpStatusCode.OK, body.ToString());
            if (condition(body))
            {
                return body;
            }

            if (TimeProvider.System.GetUtcNow() > until)
            {
                throw new TimeoutException($"{what} did not happen: {body}");
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }
}
