using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Access.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Security.Tests;

/// <summary>
/// A tenant-shared dataset with an open document and a restricted one whose source lets only its owner, Alice, read it;
/// Bob is an editor of the tenant, with a key that reads datasets (C6.3, C6.6).
/// </summary>
public abstract class RestrictedDocumentHost(PostgresFixture server) : IAsyncLifetime
{
    protected const int Dimensions = 64;

    // The chat model of the answers: the scripted provider's echoing instance answers with its prompt, so an answer holds
    // every passage it was given, and a leak would show.
    protected const string EchoChat = "echo/" + ScriptedModelProvider.ChatModel;

    private protected SecurityHost _host = null!;
    private protected Caller _alice = null!;
    private protected Caller _bob = null!;
    private protected TenantId _team;
    private protected string _dataset = string.Empty;
    private protected DocumentId _secret;
    private protected DocumentId _open;
    private protected string _secretName = string.Empty;
    private protected string _secretText = string.Empty;
    private protected string _openText = string.Empty;
    private protected string _bobKey = string.Empty;

    protected static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public virtual async ValueTask InitializeAsync()
    {
        _host = await SecurityHost.StartAsync(server, new SecurityHostOptions
        {
            Plugins = [Type.GetType("PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin, PrismRag.Plugins.Analysis.Standard", throwOnError: true)!.Assembly],
            Settings = new Dictionary<string, string?> { ["Prism:Rag:Plugins:Load:Enabled:10"] = "analysis.standard" },
        });
        _alice = await _host.SignUpAsync("alice");
        _bob = await _host.SignUpAsync("bob");
        _team = await SecurityHost.TeamAsync(_alice, $"Paths-{IdFactory.System.NewGuid():N}", (_bob, "editor"));
        var created = await SecurityHost.ReadAsync<JsonElement>(await _alice.SendAsync(HttpMethod.Post, "/rag/v1/datasets", new { name = $"paths-{IdFactory.System.NewGuid():N}", sharingScope = "workspace", templates = new[] { "builtin/general@1" }, embeddingModel = "echo/" + ScriptedModelProvider.EmbeddingModel }, _team));
        _dataset = created.GetProperty("id").GetString()!;
        var marker = IdFactory.System.NewGuid().ToString("N");
        _secretText = $"wombat restricted {marker}";
        _openText = $"wombat open {marker}";
        (_secret, _secretName) = await UploadAsync($"restricted-{marker}.txt", _secretText);
        (_open, _) = await UploadAsync($"open-{marker}.txt", _openText);
        await RestrictAsync();
        await IndexAsync();
        _bobKey = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(await _bob.SendAsync(HttpMethod.Post, "/rag/v1/api-keys", new CreateApiKeyRequest("paths", ["datasets:read"]), _team))).Secret;
    }

    public virtual async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private protected bool Leaks(string body) =>
        body.Contains(_secretText, StringComparison.Ordinal) || body.Contains(_secretName, StringComparison.Ordinal);

    private async Task<(DocumentId Id, string Name)> UploadAsync(string name, string text)
    {
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text)), "files", name);
        using var uploaded = await _alice.SendAsync(HttpMethod.Post, $"/rag/v1/datasets/{_dataset}/documents", body, _team);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
        return (DocumentId.Parse((await SecurityHost.ReadAsync<JsonElement>(uploaded)).EnumerateArray().Single().GetProperty("id").GetString()!), name);
    }

    // The restricted document's source lets Alice read it, by her address, as a connector's permission metadata would say.
    private async Task RestrictAsync()
    {
        await using var scope = _host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(_team, _alice.User, WorkspaceRole.Owner);
        var set = await scope.ServiceProvider.GetRequiredService<IDocumentSink>().SetAccessAsync(DatasetId.Parse(_dataset), _secret, [$"user:{_alice.Email}"], Cancellation);
        set.IsSuccess.Should().BeTrue(set.IsFailure ? set.Error.Message : string.Empty);
        set.Value.Changed.Should().BeTrue();
    }

    // The index records of both documents, as the indexer writes them: the restricted one with its principals.
    private async Task IndexAsync()
    {
        var search = _host.App.Services.GetRequiredService<ISearchIndexProvider>();
        await search.EnsureCollectionAsync(ChunkCollection.Spec(Dimensions), Cancellation);
        using var embedder = new HashEmbeddingGenerator(Dimensions);
        var dataset = DatasetId.Parse(_dataset);
        IndexRecord Record(DocumentId document, string text, string[]? principals)
        {
            var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [IndexFields.Kind] = "text",
                [IndexFields.Text] = text,
                [IndexFields.Title] = text,
                [IndexFields.Ordinal] = 0,
                [IndexFields.Available] = true,
                [IndexFields.Priority] = 0.0,
                [IndexFields.Language] = "en",
                [IndexFields.ChunkId] = $"{document}-0",
            };
            if (principals is not null)
            {
                fields[IndexFields.AclPrincipals] = principals;
            }

            return new IndexRecord { Id = $"{document}-r", Workspace = _team, Dataset = dataset, Document = document, Generation = 1, Fields = fields, Vector = embedder.Embed(text) };
        }

        await search.GetIndex(CollectionName.Chunks(Dimensions)).UpsertAsync(
            [Record(_open, _openText, null), Record(_secret, _secretText, DocumentAccess.Field([DocumentAccess.User(_alice.User)]))],
            Cancellation);
        await _host.ScalarAsync<int>("UPDATE documents SET active_generation = 1, status = 'succeeded' WHERE id = ANY(@ids) RETURNING 1", ("ids", new[] { _open.Value, _secret.Value }));
    }
}
