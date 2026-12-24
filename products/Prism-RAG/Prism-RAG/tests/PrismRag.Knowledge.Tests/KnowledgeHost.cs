using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Knowledge.Tests;

[CollectionDefinition(Name)]
public sealed class KnowledgeDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Knowledge database";
}

/// <summary>
/// The API host on a test server, with a team workspace whose owner has an instance of the scripted provider and its
/// embedding model as the workspace's default, so that a dataset can be created without naming a model.
/// </summary>
public sealed class KnowledgeHost(PostgresFixture server) : IAsyncLifetime
{
    public const string Email = "knowledge-owner@example.com";

    /// <summary>The name of the scripted instance of the team workspace.</summary>
    public const string Instance = "main";

    /// <summary>The team's default embedding model.</summary>
    public static string EmbeddingModel => $"{ScriptedModelProvider.EmbeddingModel}@{Instance}@{ScriptedModelProvider.ProviderId}";

    /// <summary>The largest file the tests' host accepts.</summary>
    public const long MaxFileBytes = 256 * 1024;

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    /// <summary>The team workspace the owner acts in.</summary>
    public string Team { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            // A small largest file, so that the tests of the limit send little; and the text analyser retrieval reads chunks with.
            Settings = new Dictionary<string, string?>
            {
                ["PrismRag:Knowledge:Uploads:MaxFileBytes"] = MaxFileBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["PrismRag:Plugins:Load:Enabled:1"] = "analysis.standard",
                ["PrismRag:Plugins:Load:Enabled:2"] = "parsing.web",
                ["PrismRag:Plugins:Load:Enabled:3"] = "parsing.office",

                // The scripted server of the import tests, on the loopback address an import may otherwise not reach.
                // The import's time limit is the product's default of a minute: at thirty seconds the scripted server, which answers
                // at once, missed it now and then on a loaded machine (D-R1-21).
                ["PrismRag:Knowledge:UrlImport:AllowedHosts:0"] = "localhost",
                ["PrismRag:Knowledge:UrlImport:Timeout"] = "00:01:00",
            },
            Plugins =
            [
                typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly,
                typeof(PrismRag.Plugins.Parsing.Web.ParsingWebPlugin).Assembly,
                typeof(PrismRag.Plugins.Parsing.Office.ParsingOfficePlugin).Assembly,
            ],
        }, TestContext.Current.CancellationToken);
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using var owner = await SignedInAsync(Email);
        var team = await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Knowledge team" }, cancellationToken: TestContext.Current.CancellationToken);
        Team = team!.Id!;
        owner.Workspace = Team;
        await SendAsync<JsonElement>(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = Instance, apiKey = ScriptedModelProvider.ValidKey }, HttpStatusCode.Created);
        await SendAsync<JsonElement>(owner, HttpMethod.Put, "api/v1/default-models/embedding", new { model = EmbeddingModel });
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

    /// <summary>The owner, acting in the team workspace.</summary>
    public Task<PrismRagClient> OwnerAsync() => SignedInAsync(Email, Team);

    /// <summary>A user who joins the team workspace in the role given.</summary>
    public async Task<PrismRagClient> MemberAsync(string role)
    {
        var email = $"member-{IdFactory.System.NewGuid():N}@example.com";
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

    /// <summary>A name no other test uses.</summary>
    public static string UniqueName(string stem) => $"{stem} {IdFactory.System.NewGuid():N}"[..Math.Min(stem.Length + 13, 120)];

    /// <summary>Creates a dataset and answers it with its entity tag.</summary>
    public static async Task<(JsonElement Dataset, string ETag)> CreateAsync(PrismRagClient client, object request)
    {
        using var response = await SendRawAsync(client, HttpMethod.Post, "api/v1/datasets", request);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.Created, text);
        return (JsonDocument.Parse(text).RootElement.Clone(), response.Headers.ETag!.Tag);
    }

    /// <summary>Uploads files to a dataset as a multipart body, and answers the response.</summary>
    public static async Task<HttpResponseMessage> UploadAsync(PrismRagClient client, string dataset, IEnumerable<(string Name, byte[] Content)> files, bool autoParse = false)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var body = new MultipartFormDataContent();
        foreach (var (name, content) in files)
        {
            body.Add(new ByteArrayContent(content), "files", name);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/datasets/{dataset}/documents{(autoParse ? "?autoParse=true" : string.Empty)}", UriKind.Relative)) { Content = body };
        return await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Sends a request and reads the answer, which must have the status given.</summary>
    public static async Task<T> SendAsync<T>(PrismRagClient client, HttpMethod method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK, string? ifMatch = null)
    {
        using var response = await SendRawAsync(client, method, path, body, ifMatch);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(expected, text);
        return text.Length == 0 ? default! : JsonSerializer.Deserialize<T>(text, JsonSerializerOptions.Web)!;
    }

    public static async Task<HttpResponseMessage> SendRawAsync(PrismRagClient client, HttpMethod method, string path, object? body = null, string? ifMatch = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
