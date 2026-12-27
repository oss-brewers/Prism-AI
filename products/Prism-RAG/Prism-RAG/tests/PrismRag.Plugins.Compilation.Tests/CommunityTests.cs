using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Compilation.Tests;

/// <summary>The Leiden partition (C5.6, <c>LeidenTests</c>; L07, section 3.4).</summary>
[Trait("Category", "Unit")]
public sealed class LeidenTests
{
    private static IEnumerable<WeightedEdge> Clique(params string[] nodes) =>
        nodes.SelectMany((from, position) => nodes.Skip(position + 1).Select(to => new WeightedEdge(from, to, 1)));

    private static IReadOnlyList<string[]> Partition(IReadOnlyList<DetectedCommunity> level) =>
        [.. level.Select(community => community.Members.ToArray())];

    [Fact]
    public void Two_cliques_joined_by_one_edge__are_two_communities()
    {
        string[] a = ["a1", "a2", "a3", "a4"], b = ["b1", "b2", "b3", "b4"];
        var edges = Clique(a).Concat(Clique(b)).Append(new WeightedEdge("a4", "b1", 1)).ToList();

        var levels = Leiden.Detect([.. a, .. b], edges, seed: 7);

        Partition(levels[0]).Should().BeEquivalentTo(new[] { a, b });
        levels.Should().ContainSingle("the two communities have too little between them to join");
    }

    [Fact]
    public void Three_triangles_in_a_ring__are_three_communities__with_a_modularity_no_lower_than_one_community()
    {
        string[] x = ["x1", "x2", "x3"], y = ["y1", "y2", "y3"], z = ["z1", "z2", "z3"];
        var edges = Clique(x).Concat(Clique(y)).Concat(Clique(z)).Concat([new WeightedEdge("x3", "y1", 1), new WeightedEdge("y3", "z1", 1), new WeightedEdge("z3", "x1", 1)]).ToList();
        string[] nodes = [.. x, .. y, .. z];

        var levels = Leiden.Detect(nodes, edges, seed: 1);

        Partition(levels[0]).Should().BeEquivalentTo(new[] { x, y, z });
        Leiden.Modularity(nodes, edges, levels[0].Select(community => (IReadOnlyCollection<string>)community.Members)).Should().BeGreaterThan(Leiden.Modularity(nodes, edges, [nodes]));
    }

    [Fact]
    public void A_community_smaller_than_the_least_size__joins_the_neighbour_it_is_most_joined_to__and_an_isolated_node_stays_alone()
    {
        string[] big = ["c1", "c2", "c3", "c4", "c5"];
        var edges = Clique(big).Concat([new WeightedEdge("p1", "p2", 3), new WeightedEdge("p2", "c1", 1)]).ToList();

        var levels = Leiden.Detect([.. big, "p1", "p2", "lonely"], edges, seed: 3, minSize: 3);

        Partition(levels[0]).Should().BeEquivalentTo(new[] { new[] { "c1", "c2", "c3", "c4", "c5", "p1", "p2" }, ["lonely"] });
    }

    [Fact]
    public void Two_runs_on_one_graph__give_equal_communities__and_every_level_above_0_joins_whole_communities_of_the_level_below()
    {
        var nodes = Enumerable.Range(0, 24).Select(i => $"n{i:D2}").ToList();
        var edges = nodes.SelectMany((node, i) => new[] { new WeightedEdge(node, nodes[(i + 1) % 24], 1), new WeightedEdge(node, nodes[(i + 2) % 24], 1), new WeightedEdge(node, nodes[(i + 5) % 24], 0.5) }).ToList();

        var first = Leiden.Detect(nodes, edges, seed: 42, levels: 3, minSize: 2);
        var second = Leiden.Detect(nodes.AsEnumerable().Reverse(), edges.AsEnumerable().Reverse(), seed: 42, levels: 3, minSize: 2);

        first.Select(level => level.Select(community => string.Join(',', community.Members))).Should().BeEquivalentTo(second.Select(level => level.Select(community => string.Join(',', community.Members))), options => options.WithStrictOrdering());
        first[0].SelectMany(community => community.Members).Should().BeEquivalentTo(nodes, "each node is in one community of level 0");
        for (var level = 1; level < first.Count; level++)
        {
            foreach (var community in first[level])
            {
                community.Members.Should().BeEquivalentTo(community.Children.SelectMany(child => first[level - 1][child].Members));
            }
        }
    }

    [Fact]
    public void Communities_given_for_level_0__are_kept__and_the_levels_above_found_from_them()
    {
        string[] a = ["a1", "a2", "a3", "a4"], b = ["b1", "b2", "b3", "b4"];
        var edges = Clique(a).Concat(Clique(b)).Append(new WeightedEdge("a4", "b1", 1)).ToList();

        var levels = Leiden.Detect([.. a, .. b], edges, seed: 7, level0: [["a1", "a2"], ["a3", "a4", "b1", "b2", "b3", "b4"]]);

        Partition(levels[0]).Should().BeEquivalentTo(new[] { new[] { "a1", "a2" }, ["a3", "a4", "b1", "b2", "b3", "b4"] });
    }
}

/// <summary>Communities of a graph compiled again (C5.6, <c>CommunityIncrementalTests</c>; L07, section 3.4).</summary>
[Trait("Category", "Unit")]
public sealed class CommunityIncrementalTests
{
    internal static readonly JsonElement Settings = JsonElement.Parse("""{"communities":{"levels":3,"minSize":3}}""");

    // A document for each group: four entities joined in a ring with one chord, all in one chunk.
    internal static Chunk Group(DocumentId document, int group, string? extra = null)
    {
        var names = new[] { "North", "East", "South", "West" }.Select(side => $"Group{group} {side}").ToList();
        var parts = names.Select(name => $"E|{name}|concept|Part of group {group}.")
            .Concat(names.Select((name, i) => $"R|{name}|joins|{names[(i + 1) % 4]}"))
            .Append($"R|{names[0]}|joins|{names[2]}");
        if (extra is not null)
        {
            parts = parts.Append($"E|{extra}|concept|Added later.").Append($"R|{extra}|joins|{names[0]}").Append($"R|{extra}|joins|{names[1]}");
        }

        var text = string.Join("; ", parts);
        return new Chunk
        {
            Id = Chunk.ComputeId(document, ChunkKind.Text, 0, text),
            Kind = ChunkKind.Text,
            Ordinal = 0,
            Text = text,
            TokenCount = 40,
            Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["document_id"] = document.ToString() },
        };
    }

    internal static async Task<KitCompilationContext> CompileAsync(DatasetId dataset, IReadOnlyList<Chunk> chunks, CompilationPlan plan, RuleChatClient chat, IReadOnlyList<CompiledArtifact>? stored = null, JsonElement? settings = null)
    {
        var context = new KitCompilationContext(WorkspaceId.New(), dataset, null, settings ?? Settings, chat, chunks, plan) { Stored = stored ?? [] };
        await new GraphCompiler().CompileAsync(context, TestContext.Current.CancellationToken);
        return context;
    }

    // What is stored after a run: the stored artifacts, less those deleted, with those written replacing them.
    internal static List<CompiledArtifact> After(KitCompilationContext run) =>
        [.. run.Stored.Where(artifact => !run.Deleted.Contains(artifact.Key) && run.Written.All(written => written.Key != artifact.Key)), .. run.Written];

    internal static int Reports(RuleChatClient chat) => chat.Prompts.Count(prompt => prompt.StartsWith("You write the report of a community", StringComparison.Ordinal));

    [Fact]
    public async Task A_changed_document__reports_again_only_the_community_of_its_entities()
    {
        var dataset = DatasetId.New();
        var documents = Enumerable.Range(1, 6).Select(_ => DocumentId.New()).ToList();
        var chunks = documents.Select((document, i) => Group(document, i + 1)).ToList();
        var firstChat = new RuleChatClient();
        var first = await CompileAsync(dataset, chunks, new CompilationPlan(documents, []), firstChat);
        var communities = first.Written.Where(artifact => artifact.Key.StartsWith(Communities.Prefix, StringComparison.Ordinal)).ToList();
        communities.Should().HaveCount(6);
        Reports(firstChat).Should().Be(6);

        // The sixth document gains an entity: only its group's community is new, and only it is reported.
        var changed = Group(documents[5], 6, extra: "Group6 Centre");
        var secondChat = new RuleChatClient();
        var second = await CompileAsync(dataset, [.. chunks.Take(5), changed], new CompilationPlan([documents[5]], []), secondChat, After(first));

        Reports(secondChat).Should().Be(1);
        var rewritten = second.Written.Where(artifact => artifact.Key.StartsWith(Communities.Prefix, StringComparison.Ordinal)).Should().ContainSingle().Subject;
        Communities.Members(rewritten).Should().HaveCount(5, "the group with its new entity");
        second.Deleted.Where(key => key.StartsWith(Communities.Prefix, StringComparison.Ordinal)).Should().ContainSingle();
        second.Edges.Count(edge => edge.Relation == Communities.Contains).Should().Be(25, "every community's edges are written on each run");
    }

    [Fact]
    public async Task Two_runs_on_one_graph__give_equal_keys__and_no_report_the_second_time()
    {
        var dataset = DatasetId.New();
        var documents = Enumerable.Range(1, 3).Select(_ => DocumentId.New()).ToList();
        var chunks = documents.Select((document, i) => Group(document, i + 1)).ToList();
        var first = await CompileAsync(dataset, chunks, new CompilationPlan(documents, []), new RuleChatClient());
        var chat = new RuleChatClient();

        var second = await CompileAsync(dataset, chunks, new CompilationPlan([], []), chat, After(first));

        Reports(chat).Should().Be(0);
        second.Written.Should().NotContain(artifact => artifact.Key.StartsWith(Communities.Prefix, StringComparison.Ordinal));
        second.Deleted.Should().NotContain(key => key.StartsWith(Communities.Prefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_the_option__no_community_is_built__and_those_of_an_earlier_run_go()
    {
        var dataset = DatasetId.New();
        var document = DocumentId.New();
        var first = await CompileAsync(dataset, [Group(document, 1)], new CompilationPlan([document], []), new RuleChatClient());

        var second = await CompileAsync(dataset, [Group(document, 1)], new CompilationPlan([], []), new RuleChatClient(), After(first), JsonElement.Parse("{}"));

        second.Written.Should().NotContain(artifact => artifact.Key.StartsWith(Communities.Prefix, StringComparison.Ordinal));
        second.Deleted.Should().Contain(first.Written.Where(artifact => artifact.Key.StartsWith(Communities.Prefix, StringComparison.Ordinal)).Select(artifact => artifact.Key));
    }
}

/// <summary>Community reports (C5.6, <c>CommunityReportTests</c>; L07, section 3.4).</summary>
[Trait("Category", "Unit")]
public sealed class CommunityReportTests
{
    private static readonly JsonSerializerOptions _web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task A_report_is_titled__summarised__rated__and_its_findings_cite_entities__resting_on_its_members_documents()
    {
        var document = DocumentId.New();
        var run = await CommunityIncrementalTests.CompileAsync(DatasetId.New(), [CommunityIncrementalTests.Group(document, 1)], new CompilationPlan([document], []), new RuleChatClient());

        var community = run.Written.Single(artifact => artifact.Key.StartsWith(Communities.Prefix, StringComparison.Ordinal));
        community.Title.Should().StartWith("Group of Group1");
        community.Fields["summary"].Should().StartWith("Entities around");
        community.Fields["rating"].Should().Be("6");
        community.Fields[CompiledRecords.SourceDocuments].Should().Be(document.ToString());
        community.Fields.Should().NotContainKey("fallback");
        var findings = JsonSerializer.Deserialize<List<CommunityFinding>>(community.Fields["findings"], _web)!;
        findings.Should().ContainSingle().Which.Entities.Should().ContainSingle().Which.Should().StartWith("entity/");
        community.Body.Should().Contain("- Group1");
        Communities.Level(community).Should().Be(0);
    }

    [Fact]
    public async Task An_invalid_report_is_repaired_once__then_falls_back_without_the_model()
    {
        var document = DocumentId.New();
        var chat = new RuleChatClient { BreaksReports = true };
        var run = await CommunityIncrementalTests.CompileAsync(DatasetId.New(), [CommunityIncrementalTests.Group(document, 1)], new CompilationPlan([document], []), chat);

        var community = run.Written.Single(artifact => artifact.Key.StartsWith(Communities.Prefix, StringComparison.Ordinal));
        community.Fields["fallback"].Should().Be("true");
        community.Title.Should().Contain("Group1").And.Contain("3 related");
        chat.Prompts.Count(prompt => !prompt.StartsWith("Extract the entities", StringComparison.Ordinal)).Should().Be(2, "the report and its repair");
    }

    [Fact]
    public async Task Max_reports_holds__the_rest_fall_back__and_a_later_run_reports_them()
    {
        var dataset = DatasetId.New();
        var documents = Enumerable.Range(1, 3).Select(_ => DocumentId.New()).ToList();
        var chunks = documents.Select((document, i) => CommunityIncrementalTests.Group(document, i + 1)).ToList();
        var settings = JsonElement.Parse("""{"communities":{"maxReports":1}}""");
        var firstChat = new RuleChatClient();
        var first = await CommunityIncrementalTests.CompileAsync(dataset, chunks, new CompilationPlan(documents, []), firstChat, settings: settings);

        CommunityIncrementalTests.Reports(firstChat).Should().Be(1);
        first.Written.Count(artifact => artifact.Fields.GetValueOrDefault("fallback") == "true").Should().Be(2);

        var secondChat = new RuleChatClient();
        var second = await CommunityIncrementalTests.CompileAsync(dataset, chunks, new CompilationPlan([], []), secondChat, CommunityIncrementalTests.After(first), settings);

        CommunityIncrementalTests.Reports(secondChat).Should().Be(1);
        second.Written.Where(artifact => artifact.Key.StartsWith(Communities.Prefix, StringComparison.Ordinal)).Should().ContainSingle().Which.Fields.Should().NotContainKey("fallback");
    }

    [Fact]
    public async Task Without_a_model__every_community_has_the_fallback()
    {
        var document = DocumentId.New();
        var context = new KitCompilationContext(WorkspaceId.New(), DatasetId.New(), null, CommunityIncrementalTests.Settings, null, [], new CompilationPlan([], []))
        {
            Stored = [
                new CompiledArtifact { Key = "entity/concept/a", Title = "A", Body = "First.", SourceChunkIds = ["c1"], Fields = new Dictionary<string, string> { ["type"] = "concept", [CompiledRecords.SourceDocuments] = document.ToString() } },
            ],
        };

        var entities = new[] { "a", "b", "c" }.Select(name => new CommunityEntity($"entity/concept/{name}", name.ToUpperInvariant(), "concept", $"About {name}.", [$"c-{name}"], [document.ToString()])).ToList();
        var edges = new[] { new CompiledEdge { From = entities[0].Key, To = entities[1].Key, Relation = "joins" }, new CompiledEdge { From = entities[1].Key, To = entities[2].Key, Relation = "joins" } };
        var warnings = new List<StageWarning>();

        await Communities.BuildAsync(context, JsonElement.Parse("{}"), entities, edges, new HashSet<string>(), [], warnings, TestContext.Current.CancellationToken);

        var community = context.Written.Should().ContainSingle().Subject;
        community.Fields["fallback"].Should().Be("true");
        community.Title.Should().Be("B and 2 related", "the member with the most relations names it");
        community.Fields["summary"].Should().Contain("A: About a.");
    }
}
