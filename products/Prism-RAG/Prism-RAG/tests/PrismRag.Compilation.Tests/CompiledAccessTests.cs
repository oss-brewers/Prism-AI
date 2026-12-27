using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Tests;

/// <summary>Access to compiled knowledge from the documents it rests on (C5.4, <c>ArtifactAccessTests</c>, <c>CompiledAccessTests</c>; L07, section 4).</summary>
[Trait("Category", "Unit")]
public sealed class CompiledAccessTests
{
    private static readonly DocumentId _open = DocumentId.New();

    private static readonly DocumentId _restricted = DocumentId.New();

    private sealed class Directory(params DocumentId[] unreadable) : IDocumentAccessDirectory
    {
        public Task<IReadOnlySet<DocumentId>> UnreadableAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<DocumentId>>(documents.Where(unreadable.Contains).ToHashSet());
    }

    private static Artifact Entity(string key, params DocumentId[] documents)
    {
        var descriptions = documents.ToDictionary(document => document.ToString(), document => document == _restricted ? "The secret project codename." : "A supplier of steel.");
        var sources = documents.ToDictionary(document => document.ToString(), document => new List<string> { document == _restricted ? "c-secret" : "c-open" });
        var fields = new Dictionary<string, string>
        {
            ["type"] = "organisation",
            [CompiledRecords.SourceDocuments] = string.Join(',', documents.Select(document => document.ToString())),
            [CompiledRecords.Descriptions] = JsonSerializer.Serialize(descriptions),
            [CompiledRecords.SourcesByDocument] = JsonSerializer.Serialize(sources),
        };
        return new Artifact
        {
            Id = Guid.CreateVersion7(),
            DatasetId = DatasetId.New(),
            Kind = ArtifactKinds.Graph,
            Slug = key,
            Title = "Acme",
            Body = JsonSerializer.Serialize(new { body = string.Join(" ", descriptions.Values), fields }),
            Sources = JsonSerializer.Serialize(sources.Values.SelectMany(list => list)),
        };
    }

    private static Artifact OfDocument(DocumentId document) => new()
    {
        Id = Guid.CreateVersion7(),
        DatasetId = DatasetId.New(),
        DocumentId = document,
        Kind = ArtifactKinds.Tree,
        Slug = "tree/1/x",
        Title = "Summary",
        Body = JsonSerializer.Serialize(new { body = "A summary.", fields = new Dictionary<string, string>() }),
        Sources = "[]",
    };

    [Fact]
    public async Task A_caller_who_may_read_every_source__sees_the_artifacts_as_stored()
    {
        var rows = new[] { Entity("entity/acme", _open, _restricted), OfDocument(_restricted) };

        var visible = await new CompiledAccess(new Directory()).VisibleAsync(rows, TestContext.Current.CancellationToken);

        visible.Should().HaveCount(2);
        visible[0].Compiled.Body.Should().Contain("secret");
    }

    [Fact]
    public async Task An_entity_resting_also_on_an_unreadable_document__is_rebuilt_without_its_description_or_sources()
    {
        var visible = await new CompiledAccess(new Directory(_restricted)).VisibleAsync([Entity("entity/acme", _open, _restricted)], TestContext.Current.CancellationToken);

        var entity = visible.Should().ContainSingle().Subject.Compiled;
        entity.Body.Should().Be("A supplier of steel.");
        entity.SourceChunkIds.Should().Equal("c-open");
        entity.Fields[CompiledRecords.SourceDocuments].Should().Be(_open.ToString());
        entity.Fields[CompiledRecords.Descriptions].Should().NotContain("secret");
    }

    [Fact]
    public async Task An_entity_resting_only_on_unreadable_documents__and_a_document_artifact_of_one__are_left_out()
    {
        var rows = new[] { Entity("entity/secret", _restricted), OfDocument(_restricted), OfDocument(_open) };

        var visible = await new CompiledAccess(new Directory(_restricted)).VisibleAsync(rows, TestContext.Current.CancellationToken);

        visible.Should().ContainSingle().Which.Row.DocumentId.Should().Be(_open);
    }

    [Fact]
    public async Task Without_a_directory__nothing_is_withheld()
    {
        var visible = await new CompiledAccess(null).VisibleAsync([Entity("entity/secret", _restricted)], TestContext.Current.CancellationToken);

        visible.Should().ContainSingle();
    }

    [Fact]
    public async Task A_community_resting_on_a_document_the_caller_may_not_read__is_not_shown__as_it_cannot_be_rebuilt()
    {
        static Artifact Community(string key, params DocumentId[] documents) => new()
        {
            Id = Guid.CreateVersion7(),
            DatasetId = DatasetId.New(),
            Kind = ArtifactKinds.Graph,
            Slug = key,
            Title = "Suppliers",
            Body = JsonSerializer.Serialize(new { body = "Acme and others.", fields = new Dictionary<string, string> { ["level"] = "0", [CompiledRecords.SourceDocuments] = string.Join(',', documents.Select(document => document.ToString())) } }),
            Sources = "[]",
        };

        var visible = await new CompiledAccess(new Directory(_restricted)).VisibleAsync([Community("community/0/open", _open), Community("community/0/mixed", _open, _restricted)], TestContext.Current.CancellationToken);

        visible.Select(entry => entry.Row.Slug).Should().Equal("community/0/open");
    }
}
