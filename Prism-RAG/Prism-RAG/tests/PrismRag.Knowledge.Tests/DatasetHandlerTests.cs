using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

[Trait("Category", "Unit")]
public sealed class DatasetNameConflictTests
{
    [Fact]
    public void Only_the_unique_index_of_the_names__is_a_name_conflict()
    {
        Datasets.IsNameConflict(new DbUpdateException("other")).Should().BeFalse();
        Datasets.IsNameConflict(new DbUpdateException("other", new PostgresException("duplicate", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation))).Should().BeFalse("another unique index is not the names'");
        Datasets.IsNameConflict(new DbUpdateException("other", new PostgresException("bad", "ERROR", "ERROR", PostgresErrorCodes.CheckViolation))).Should().BeFalse();
    }
}

/// <summary>The handlers called as the API calls them, where the permission filter does not stand before them.</summary>
[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class DatasetHandlerTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private async Task<Result<T>> DispatchAsync<T>(Func<IDispatcher, Task<Result<T>>> send, UserId? user = null)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team), user, user is null ? null : WorkspaceRole.Owner);
        return await send(scope.ServiceProvider.GetRequiredService<IDispatcher>());
    }

    [Fact]
    public async Task A_dataset_that_is_gone__is_not_found_by_any_handler__and_creation_needs_a_user()
    {
        var workspace = WorkspaceId.Parse(fixture.Team);
        var missing = DatasetId.New(IdFactory.System);

        var updated = await DispatchAsync(dispatcher => dispatcher.SendAsync(new UpdateDatasetCommand(workspace, missing, new UpdateDatasetRequest(Priority: 1), 0), Cancellation));
        var deleted = await DispatchAsync(dispatcher => dispatcher.SendAsync(new DeleteDatasetCommand(workspace, missing), Cancellation));
        var read = await DispatchAsync(dispatcher => dispatcher.QueryAsync(new GetDatasetQuery(workspace, missing), Cancellation));
        var stats = await DispatchAsync(dispatcher => dispatcher.QueryAsync(new GetDatasetStatsQuery(workspace, missing), Cancellation));
        var anonymous = await DispatchAsync(dispatcher => dispatcher.SendAsync(new CreateDatasetCommand(workspace, new CreateDatasetRequest("Nobody's")), Cancellation));

        new[] { updated.Error.Code, deleted.Error.Code, read.Error.Code, stats.Error.Code }.Should().OnlyContain(code => code == KnowledgeErrors.DatasetNotFound);
        anonymous.Error.Kind.Should().Be(ErrorKind.Forbidden);
    }

    [Fact]
    public async Task An_empty_dataset_takes_another_embedding_model_with_its_dimensions__but_one_with_chunks_does_not()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = (await SendAsync<JsonElement>(owner, HttpMethod.Get, "api/v1/provider-instances")).EnumerateArray().Single(item => item.GetProperty("name").GetString() == Instance).GetProperty("id").GetString();
        var model = $"hand-embed-{IdFactory.System.NewGuid():N}"[..20];
        await SendAsync<JsonElement>(owner, HttpMethod.Post, $"api/v1/provider-instances/{instance}/models", new { name = model, capabilities = new[] { "embedding" }, contextWindow = 512, embeddingDimensions = 32 }, HttpStatusCode.Created);
        var (dataset, etag) = await CreateAsync(owner, new { name = UniqueName("Remodel") });
        var id = dataset.GetProperty("id").GetString()!;
        var path = $"api/v1/datasets/{id}";

        using var unknown = await SendRawAsync(owner, HttpMethod.Patch, path, new { embeddingModel = $"nowhere@{Instance}@{ScriptedModelProvider.ProviderId}" }, etag);
        using var badScope = await SendRawAsync(owner, HttpMethod.Patch, path, new { sharingScope = "everyone" }, etag);
        using var changed = await SendRawAsync(owner, HttpMethod.Patch, path, new { embeddingModel = $"{model}@{Instance}@{ScriptedModelProvider.ProviderId}" }, etag);
        var body = JsonDocument.Parse(await changed.Content.ReadAsStringAsync(Cancellation)).RootElement;
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team)))
        {
            var context = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            var row = await context.Datasets.SingleAsync(candidate => candidate.Id == DatasetId.Parse(id), Cancellation);
            row.RecordStats(new DatasetStats(1, 3, 30, 100));
            await context.SaveChangesAsync(Cancellation);
        }

        using var tagged = await SendRawAsync(owner, HttpMethod.Get, path);
        using var locked = await SendRawAsync(owner, HttpMethod.Patch, path, new { embeddingModel = EmbeddingModel }, tagged.Headers.ETag!.Tag);

        ((int)unknown.StatusCode).Should().BeInRange(400, 499);
        badScope.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed.StatusCode.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("embeddingDimensions").GetInt32().Should().Be(32);
        locked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await locked.Content.ReadAsStringAsync(Cancellation)).Should().Contain(KnowledgeErrors.EmbeddingModelLocked);
    }

    [Fact]
    public async Task A_name_that_is_empty__is_refused__and_lists_sort_by_several_keys()
    {
        using var owner = await fixture.OwnerAsync();
        var stem = $"Sort{IdFactory.System.NewGuid():N}"[..16];
        await CreateAsync(owner, new { name = $"{stem} a" });
        await CreateAsync(owner, new { name = $"{stem} b" });

        using var empty = await SendRawAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = " " });
        var sorted = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets?search={stem}&sort=createdAt,-updatedAt,name");
        var reversed = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"api/v1/datasets?search={stem}&sort=-createdAt,-name");
        var unfiltered = await SendAsync<JsonElement>(owner, HttpMethod.Get, "api/v1/datasets?search=&limit=1");
        unfiltered.GetProperty("items").GetArrayLength().Should().Be(1);

        empty.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await empty.Content.ReadAsStringAsync(Cancellation)).Should().Contain("\"name\"");
        sorted.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Should().Equal($"{stem} a", $"{stem} b");
        reversed.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()).Should().Equal($"{stem} b", $"{stem} a");
        Cursors.Decode(Cursors.Encode("at:2")).Should().Be("at:2");
    }
}
