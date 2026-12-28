using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Access;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Pipeline;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Retrieval.Tests;

/// <summary>
/// Step 150 (design document 06, section 2; FR-CON-011): a caller reads the records of open documents and of the documents
/// whose access list holds them or a group of theirs; the workspace's owners and admins, and a dataset's owner for that
/// dataset, read every document; a caller who is no user reads open documents only; a store that cannot filter in its
/// query has the filter applied to the candidates with the same outcome; and the direct reads of the agentic tools honour
/// the same lists.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AclFilterStepTests
{
    private static readonly Guid _finance = IdFactory.System.NewGuid();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_member__sees_open_documents_and_those_that_name_them_or_their_group__and_nothing_else()
    {
        using var harness = new RetrievalHarness();
        var bob = TestSubjects.New();
        await SeedAsync(harness, bob);
        harness.Access.Caller = new CallerAccess(bob, WorkspaceRole.Editor, [DocumentAccess.User(bob), DocumentAccess.Group(_finance.ToString("D"))]);

        var response = await harness.ResponseAsync("travel budget rules", request => request with { IncludeTrace = true });

        response.Chunks.Select(chunk => chunk.Id).Should().BeEquivalentTo("open", "bob", "finance");
        response.Trace!.Steps.Should().Contain(step => step.Id == RetrievalSteps.Access && step.Notes.Contains("Document access lists were applied in the store."));
    }

    [Theory]
    [InlineData(WorkspaceRole.Owner)]
    [InlineData(WorkspaceRole.Admin)]
    public async Task The_workspaces_owners_and_admins__see_every_document(WorkspaceRole role)
    {
        using var harness = new RetrievalHarness();
        await SeedAsync(harness, TestSubjects.New());
        harness.Access.Caller = new CallerAccess(TestSubjects.New(), role, []);

        var response = await harness.ResponseAsync("travel budget rules");

        response.Chunks.Select(chunk => chunk.Id).Should().BeEquivalentTo("open", "bob", "finance", "nobody", "other");
        harness.Search.Searches.Should().OnlyContain(search => search.Filter == null, "no access filter is added for them");
    }

    [Fact]
    public async Task A_datasets_owner__sees_every_document_of_it__and_only_the_permitted_ones_of_another()
    {
        using var harness = new RetrievalHarness();
        var owner = TestSubjects.New();
        var other = DatasetId.New();
        harness.Catalog.Datasets[harness.Dataset] = harness.Catalog.Datasets[harness.Dataset] with { Owner = owner };
        harness.Catalog.Datasets[other] = new SearchableDataset(other, harness.Workspace, "Other", "en", RetrievalHarness.Model, RetrievalHarness.Dimensions, 0) { Owner = TestSubjects.New() };
        await SeedAsync(harness, TestSubjects.New());
        await harness.SeedAsync(
            new Seed("elsewhere-open", "travel budget rules elsewhere", DocumentId.New(), Dataset: other),
            new Seed("elsewhere-closed", "travel budget rules elsewhere", DocumentId.New(), Dataset: other) { Acl = [DocumentAccess.User(TestSubjects.New())] });
        harness.Access.Caller = new CallerAccess(owner, WorkspaceRole.Viewer, [DocumentAccess.User(owner)]);

        var mine = await harness.ResponseAsync("travel budget rules");
        var both = await harness.ResponseAsync("travel budget rules", request => request with { Datasets = [harness.Dataset, other] });

        mine.Chunks.Select(chunk => chunk.Id).Should().BeEquivalentTo(["open", "bob", "finance", "nobody", "other"], "the owner's own dataset is read whole: no filter");
        both.Chunks.Select(chunk => chunk.Id).Should().BeEquivalentTo("open", "bob", "finance", "nobody", "other", "elsewhere-open");
    }

    [Fact]
    public async Task A_caller_who_is_no_user__sees_open_documents_only()
    {
        using var harness = new RetrievalHarness();
        await SeedAsync(harness, TestSubjects.New());
        harness.Access.Caller = CallerAccess.Nobody;

        var response = await harness.ResponseAsync("travel budget rules");

        response.Chunks.Select(chunk => chunk.Id).Should().Equal("open");
    }

    [Fact]
    public async Task A_store_that_cannot_filter_in_its_query__has_the_lists_applied_to_the_candidates__with_the_same_outcome()
    {
        using var harness = new RetrievalHarness(SearchCapabilities.FilterPushdown);
        var bob = TestSubjects.New();
        harness.Catalog.Datasets[harness.Dataset] = harness.Catalog.Datasets[harness.Dataset] with { MetadataFields = [new MetadataFieldDefinition("team", "text")] };
        await SeedAsync(harness, bob);
        harness.Access.Caller = new CallerAccess(bob, WorkspaceRole.Viewer, [DocumentAccess.User(bob)]);

        var response = await harness.ResponseAsync("travel budget rules", request => request with
        {
            IncludeTrace = true,
            Settings = request.Settings with { MetadataFilter = new MetadataFilterSettings("manual", [new MetadataCondition("team", "=", System.Text.Json.JsonSerializer.SerializeToElement("travel"))]) },
        });

        response.Chunks.Select(chunk => chunk.Id).Should().BeEquivalentTo("open", "bob");
        response.Trace!.Steps.Single(step => step.Id == RetrievalSteps.Access).Notes.Should().Contain(note => note.Contains("applied to the candidates", StringComparison.Ordinal));
    }

    [Fact]
    public void The_decision__has_no_filter_for_whoever_sees_every_dataset_read_whole()
    {
        var owner = TestSubjects.New();
        var dataset = new SearchableDataset(DatasetId.New(), TenantId.New(), "D", "en", "m", 4, 0) { Owner = owner };

        DocumentAccessFilter.Decide(new CallerAccess(owner, WorkspaceRole.Viewer, []), [dataset]).Should().BeNull();
        DocumentAccessFilter.Decide(new CallerAccess(TestSubjects.New(), WorkspaceRole.Admin, []), [dataset]).Should().BeNull();
        DocumentAccessFilter.Decide(CallerAccess.Nobody, [dataset]).Should().Be(Filter.Not(Filter.Exists(IndexFields.AclPrincipals)));
        DocumentAccessFilter.Decide(new CallerAccess(TestSubjects.New(), WorkspaceRole.Viewer, ["user:x", DocumentAccess.Restricted]), [])
            .Should().Be(Filter.Or(Filter.Not(Filter.Exists(IndexFields.AclPrincipals)), Filter.In(IndexFields.AclPrincipals, "user:x")), "the marker is never a caller's principal");
    }

    [Fact]
    public async Task The_agentic_reads__honour_the_lists__and_a_document_the_caller_may_not_read_is_not_found()
    {
        using var harness = new RetrievalHarness();
        var bob = TestSubjects.New();
        var closed = DocumentId.New();
        await harness.SeedAsync(
            new Seed("open", "Invoice INV-1 is open.", Ordinal: 1),
            new Seed("closed", "Invoice INV-2 is secret.", closed, Ordinal: 2) { Acl = [DocumentAccess.User(TestSubjects.New())] });
        harness.Access.Caller = new CallerAccess(bob, WorkspaceRole.Viewer, [DocumentAccess.User(bob)]);
        await using var scope = harness.Services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<IChunkReader>();

        var grep = await reader.GrepAsync(new ChunkScope([harness.Dataset]), "INV-", Cancellation);
        var named = await reader.ListAsync(new ChunkScope([harness.Dataset]) { Documents = [closed] }, closed, ["closed"], 1, Cancellation);
        var semantic = await reader.SearchSemanticAsync(new ChunkScope([harness.Dataset]), "secret invoice", 10, Cancellation);

        grep.Value.Select(hit => hit.Chunk.Id).Should().Equal("open");
        named.Error.Code.Should().Be(RetrievalErrors.DocumentNotFound);
        semantic.Value.Select(hit => hit.Chunk.Id).Should().Equal("open");
    }

    [Fact]
    public async Task The_step__joins_the_filter_it_finds__in_the_store_and_on_the_candidates()
    {
        var caller = new CallerAccess(TestSubjects.New(), WorkspaceRole.Viewer, ["user:x"]);
        var dataset = new SearchableDataset(DatasetId.New(), TenantId.New(), "D", "en", "m", 4, 0);
        var expected = DocumentAccessFilter.Decide(caller, [dataset])!;
        var pushed = new PrismRag.Abstractions.Retrieval.RetrievalContext(dataset.Workspace, "q") { Filter = Filter.Eq(IndexFields.Kind, "text") };
        var candidates = new PrismRag.Abstractions.Retrieval.RetrievalContext(dataset.Workspace, "q");
        var pushedRun = new RetrievalRun(new RetrievalRequest("q", [dataset.Id])) { Datasets = [dataset] };
        var candidatesRun = new RetrievalRun(new RetrievalRequest("q", [dataset.Id])) { Datasets = [dataset], PostFilter = Filter.Eq(IndexFields.Kind, "text") };
        pushed.Items[RetrievalRun.Key] = pushedRun;
        candidates.Items[RetrievalRun.Key] = candidatesRun;
        var access = new FakeAccess { Caller = caller };

        await new AclFilterStep(new DocumentAccessFilter(access), new InMemorySearchIndexProvider()).InvokeAsync(pushed, Contexts.Done, Cancellation);
        await new AclFilterStep(new DocumentAccessFilter(access), new InMemorySearchIndexProvider(SearchCapabilities.FilterPushdown)).InvokeAsync(candidates, Contexts.Done, Cancellation);

        pushed.Filter.Should().Be(Filter.And(Filter.Eq(IndexFields.Kind, "text"), expected));
        candidatesRun.PostFilter.Should().Be(Filter.And(Filter.Eq(IndexFields.Kind, "text"), expected));
        (pushedRun.AccessFilter, candidatesRun.AccessFilter).Should().Be((expected, expected));
    }

    // Five documents in the harness's dataset: open, Bob's, the finance group's, one whose list maps to no one, one of another user.
    private static Task SeedAsync(RetrievalHarness harness, string bob) => harness.SeedAsync(
        new Seed("open", "travel budget rules", DocumentId.New()) { Metadata = new Dictionary<string, object?> { ["team"] = "travel" } },
        new Seed("bob", "travel budget rules for bob", DocumentId.New()) { Acl = [DocumentAccess.User(bob)], Metadata = new Dictionary<string, object?> { ["team"] = "travel" } },
        new Seed("finance", "travel budget rules for finance", DocumentId.New()) { Acl = [DocumentAccess.Group(_finance.ToString("D"))] },
        new Seed("nobody", "travel budget rules for nobody", DocumentId.New()) { Acl = [] },
        new Seed("other", "travel budget rules for someone", DocumentId.New()) { Acl = [DocumentAccess.User(TestSubjects.New())] });
}
