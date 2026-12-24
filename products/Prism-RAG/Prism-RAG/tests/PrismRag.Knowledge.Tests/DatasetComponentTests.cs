using System.Net;
using System.Text.Json;
using PrismRag.Knowledge.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.Testing.Models;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class CreateDatasetTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_an_embedding_model__the_workspace_default_is_used__with_its_dimensions()
    {
        using var owner = await fixture.OwnerAsync();
        var name = UniqueName("Handbooks");

        var (dataset, etag) = await CreateAsync(owner, new { name, description = "Staff handbooks", sharingScope = "workspace", priority = 10 });

        dataset.GetProperty("name").GetString().Should().Be(name);
        dataset.GetProperty("embeddingModel").GetString().Should().Be(EmbeddingModel);
        dataset.GetProperty("embeddingDimensions").GetInt32().Should().Be(64);
        dataset.GetProperty("sharingScope").GetString().Should().Be("workspace");
        dataset.GetProperty("priority").GetInt32().Should().Be(10);
        dataset.GetProperty("parsingMode").GetProperty("template").GetString().Should().Be("general");
        dataset.GetProperty("parsingMode").GetProperty("chunker").GetProperty("chunkSize").GetInt32().Should().Be(512);
        dataset.GetProperty("stats").GetProperty("documents").GetInt64().Should().Be(0);
        dataset.GetProperty("id").GetString().Should().StartWith("ds_");
        etag.Should().StartWith("\"");
    }

    [Fact]
    public async Task A_name_is_unique_per_owner__whatever_its_case__but_another_owner_may_use_it()
    {
        using var owner = await fixture.OwnerAsync();
        using var editor = await fixture.MemberAsync("editor");
        var name = UniqueName("Contracts");
        await CreateAsync(owner, new { name });

        using var duplicate = await SendRawAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = name.ToUpperInvariant() });
        var theirs = await CreateAsync(editor, new { name });

        duplicate.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await duplicate.Content.ReadAsStringAsync(Cancellation)).Should().Contain(KnowledgeErrors.DatasetNameTaken).And.Contain("\"name\"");
        theirs.Dataset.GetProperty("name").GetString().Should().Be(name);
    }

    [Fact]
    public async Task A_model_named__is_described__and_a_wrong_one_is_refused()
    {
        using var owner = await fixture.OwnerAsync();

        var (dataset, _) = await CreateAsync(owner, new { name = UniqueName("Named"), embeddingModel = EmbeddingModel, template = "one", chunker = new { chunkSize = 256, overlapPercent = 10, delimiters = new[] { "\n" } } });
        using var notAReference = await SendRawAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = UniqueName("Bad"), embeddingModel = "not a reference" });
        using var chatModel = await SendRawAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = UniqueName("Chat"), embeddingModel = $"{ScriptedModelProvider.ChatModel}@{Instance}@{ScriptedModelProvider.ProviderId}" });
        using var badTemplate = await SendRawAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = UniqueName("Novel"), template = "novel" });
        using var badScope = await SendRawAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = UniqueName("Scope"), sharingScope = "everyone" });

        dataset.GetProperty("parsingMode").GetProperty("template").GetString().Should().Be("one");
        dataset.GetProperty("parsingMode").GetProperty("chunker").GetProperty("chunkSize").GetInt32().Should().Be(256);
        notAReference.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await notAReference.Content.ReadAsStringAsync(Cancellation)).Should().Contain(ModelsErrorCodes.ReferenceInvalid);
        ((int)chatModel.StatusCode).Should().Be(422);
        (await chatModel.Content.ReadAsStringAsync(Cancellation)).Should().Contain(ModelsErrorCodes.CapabilityMissing);
        (await badTemplate.Content.ReadAsStringAsync(Cancellation)).Should().Contain(KnowledgeErrors.TemplateUnknown);
        badScope.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Without_a_default_embedding_model__creation_says_none_is_configured()
    {
        // The owner's personal workspace has no provider instance, so no default embedding model.
        using var owner = await fixture.SignedInAsync(Email);

        using var response = await SendRawAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = UniqueName("Lonely") });

        ((int)response.StatusCode).Should().Be(422);
        (await response.Content.ReadAsStringAsync(Cancellation)).Should().Contain(ModelsErrorCodes.NotConfigured);
    }

    [Fact]
    public async Task A_viewer__cannot_create_a_dataset()
    {
        using var viewer = await fixture.MemberAsync("viewer");

        using var response = await SendRawAsync(viewer, HttpMethod.Post, "api/v1/datasets", new { name = UniqueName("Viewer") });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class ListDatasetsTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static IReadOnlyList<string> Names(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()!)];

    [Fact]
    public async Task A_member_sees_their_own_private_datasets_and_those_shared__searches__sorts_and_pages()
    {
        using var owner = await fixture.OwnerAsync();
        using var editor = await fixture.MemberAsync("editor");
        var stem = $"List{PrismRag.SharedKernel.Ids.IdFactory.System.NewGuid():N}"[..16];
        await CreateAsync(owner, new { name = $"{stem} owner private" });
        await CreateAsync(owner, new { name = $"{stem} owner shared", sharingScope = "workspace" });
        await CreateAsync(editor, new { name = $"{stem} editor private" });
        await CreateAsync(editor, new { name = $"{stem} editor b" });

        var asEditor = await SendAsync<JsonElement>(editor, HttpMethod.Get, $"api/v1/datasets?search={stem.ToUpperInvariant()}&sort=name&includeTotal=true");
        var newest = await SendAsync<JsonElement>(editor, HttpMethod.Get, $"api/v1/datasets?search={stem}&limit=2");
        var next = await SendAsync<JsonElement>(editor, HttpMethod.Get, $"api/v1/datasets?search={stem}&limit=2&cursor={newest.GetProperty("nextCursor").GetString()}");
        var descending = await SendAsync<JsonElement>(editor, HttpMethod.Get, $"api/v1/datasets?search={stem}&sort=-name,updatedAt");
        using var unknownSort = await SendRawAsync(editor, HttpMethod.Get, "api/v1/datasets?sort=size");

        Names(asEditor).Should().Equal($"{stem} editor b", $"{stem} editor private", $"{stem} owner shared");
        asEditor.GetProperty("total").GetInt64().Should().Be(3);
        Names(newest).Should().Equal($"{stem} editor b", $"{stem} editor private");
        Names(next).Should().Equal($"{stem} owner shared");
        next.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        Names(descending).Should().Equal($"{stem} owner shared", $"{stem} editor private", $"{stem} editor b");
        unknownSort.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}

[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class UpdateDatasetTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_change__needs_the_current_entity_tag()
    {
        using var owner = await fixture.OwnerAsync();
        var (dataset, etag) = await CreateAsync(owner, new { name = UniqueName("Tagged") });
        var path = $"api/v1/datasets/{dataset.GetProperty("id").GetString()}";

        using var missing = await SendRawAsync(owner, HttpMethod.Patch, path, new { priority = 5 });
        using var first = await SendRawAsync(owner, HttpMethod.Patch, path, new { priority = 5 }, etag);
        using var stale = await SendRawAsync(owner, HttpMethod.Patch, path, new { priority = 6 }, etag);
        using var read = await SendRawAsync(owner, HttpMethod.Get, path);

        ((int)missing.StatusCode).Should().Be(428);
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Cancellation));
        first.Headers.ETag!.Tag.Should().NotBe(etag);
        stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        read.Headers.ETag!.Tag.Should().Be(first.Headers.ETag.Tag);
        JsonDocument.Parse(await read.Content.ReadAsStringAsync(Cancellation)).RootElement.GetProperty("priority").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task An_editor_edits_a_shared_dataset__but_cannot_change_its_sharing_or_delete_it()
    {
        using var owner = await fixture.OwnerAsync();
        using var editor = await fixture.MemberAsync("editor");
        var (dataset, etag) = await CreateAsync(owner, new { name = UniqueName("Shared"), sharingScope = "workspace" });
        var path = $"api/v1/datasets/{dataset.GetProperty("id").GetString()}";

        var edited = await SendAsync<JsonElement>(editor, HttpMethod.Patch, path, new { description = "Edited", template = "one" }, ifMatch: etag);
        using var tagged = await SendRawAsync(editor, HttpMethod.Get, path);
        using var unshare = await SendRawAsync(editor, HttpMethod.Patch, path, new { sharingScope = "private" }, tagged.Headers.ETag!.Tag);
        using var delete = await SendRawAsync(editor, HttpMethod.Delete, path);

        edited.GetProperty("description").GetString().Should().Be("Edited");
        edited.GetProperty("parsingMode").GetProperty("template").GetString().Should().Be("one");
        unshare.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        delete.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_owner_renames__changes_the_model_of_an_empty_dataset__and_deletes__after_which_it_is_gone()
    {
        using var owner = await fixture.OwnerAsync();
        var (dataset, etag) = await CreateAsync(owner, new { name = UniqueName("Lifecycle") });
        var taken = UniqueName("Taken");
        await CreateAsync(owner, new { name = taken });
        var path = $"api/v1/datasets/{dataset.GetProperty("id").GetString()}";

        using var clash = await SendRawAsync(owner, HttpMethod.Patch, path, new { name = taken }, etag);
        using var invalidPriority = await SendRawAsync(owner, HttpMethod.Patch, path, new { priority = 500 }, etag);
        using var invalidChunker = await SendRawAsync(owner, HttpMethod.Patch, path, new { chunker = new { chunkSize = 1, overlapPercent = 0, delimiters = new[] { "\n" } } }, etag);
        var renamed = await SendAsync<JsonElement>(owner, HttpMethod.Patch, path, new { name = "  Renamed  ", embeddingModel = EmbeddingModel, sharingScope = "workspace" }, ifMatch: etag);
        var stats = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{path}/stats");
        await SendAsync<JsonElement>(owner, HttpMethod.Delete, path, expected: HttpStatusCode.NoContent);
        using var gone = await SendRawAsync(owner, HttpMethod.Get, path);
        var listed = await SendAsync<JsonElement>(owner, HttpMethod.Get, "api/v1/datasets?search=Renamed");

        clash.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await clash.Content.ReadAsStringAsync(Cancellation)).Should().Contain(KnowledgeErrors.DatasetNameTaken);
        (await invalidPriority.Content.ReadAsStringAsync(Cancellation)).Should().Contain("\"priority\"");
        (await invalidChunker.Content.ReadAsStringAsync(Cancellation)).Should().Contain("chunker.chunkSize");
        renamed.GetProperty("name").GetString().Should().Be("Renamed");
        renamed.GetProperty("sharingScope").GetString().Should().Be("workspace");
        stats.GetProperty("chunks").GetInt64().Should().Be(0);
        gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        listed.GetProperty("items").EnumerateArray().Should().NotContain(item => item.GetProperty("id").GetString() == dataset.GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_private_dataset__does_not_exist_for_another_member()
    {
        using var owner = await fixture.OwnerAsync();
        using var admin = await fixture.MemberAsync("admin");
        var (dataset, _) = await CreateAsync(owner, new { name = UniqueName("Secret") });

        using var read = await SendRawAsync(admin, HttpMethod.Get, $"api/v1/datasets/{dataset.GetProperty("id").GetString()}");
        using var nonsense = await SendRawAsync(owner, HttpMethod.Get, "api/v1/datasets/not-an-id");

        read.StatusCode.Should().Be(HttpStatusCode.NotFound);
        nonsense.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
