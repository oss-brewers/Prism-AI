using Microsoft.Extensions.DependencyInjection;
using PrismRag.Memory.Application;
using PrismRag.Memory.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Memory.Tests;

/// <summary>The search of memories (FR-MEM-007…009): hybrid, without forgotten items, per end user where asked, with filters.</summary>
[Trait("Category", "Component")]
public sealed class MemorySearchTests
{
    private static readonly DateTimeOffset _monday = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static MemoryMessageInput Said(string content, string endUser = "dana", string session = "s1", DateTimeOffset? at = null, string agent = "concierge") =>
        new(MemoryRoles.User, content) { EndUser = endUser, SessionId = session, AgentId = agent, At = at ?? _monday };

    /// <summary>A model that turns each user message into an item of the type asked, word for word.</summary>
    private static void Verbatim(MemoryHarness harness, params string[] types) =>
        harness.Chat.Answer = (type, user) => types.Contains(type)
            ? [.. user.Split('\n').Where(line => line.StartsWith('[', StringComparison.Ordinal)).Select(line => ExtractingChatClient.Item(line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..], [int.Parse(line[1..line.IndexOf(']', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture)], type == MemoryTypes.Episodic ? "2026-11-30" : null))]
            : [];

    [Fact]
    public async Task A_fact_stated_in_one_session__is_recalled_in_another()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync(new MemoryRequest("Preferences"));
        harness.Chat.Items[MemoryTypes.Semantic] = [ExtractingChatClient.Item("The user prefers green tea to coffee.", [1])];
        await harness.WriteAsync(memory.Id, Said("Please remember that I prefer green tea to coffee.", session: "monday"));
        await harness.ExtractAsync(memory.Id);

        var recalled = await harness.SearchAsync(new MemoryQuery([memory.Id], "What should I drink, tea or coffee?") { EndUser = "dana", SessionId = null });

        var hits = recalled.Value;
        hits.Should().NotBeEmpty();
        hits.Select(hit => hit.Content).Should().Contain("The user prefers green tea to coffee.");
        hits.Should().BeInDescendingOrder(hit => hit.Score);
        hits.Should().OnlyContain(hit => hit.Memory == memory.Id);
        var item = hits.First(hit => hit.Type == MemoryTypes.Semantic);
        (item.At, item.EndUser).Should().Be((_monday, "dana"));
    }

    [Fact]
    public async Task A_forgotten_item__is_not_recalled__until_it_is_recalled_again()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync(new MemoryRequest("Preferences") { Types = [MemoryTypes.Raw, MemoryTypes.Semantic] });
        harness.Chat.Items[MemoryTypes.Semantic] = [ExtractingChatClient.Item("The user's cat is called Miso.", [1])];
        await harness.WriteAsync(memory.Id, Said("My cat is called Miso."));
        await harness.ExtractAsync(memory.Id);
        var query = new MemoryQuery([memory.Id], "What is the cat called?") { Types = [MemoryTypes.Semantic], EndUser = "dana" };
        var item = (await harness.SearchAsync(query)).Value.Single();

        var forgotten = await harness.InAsync(services => services.GetRequiredService<Memories>().UpdateItemAsync(memory.Id, item.Id, new UpdateMemoryItemRequest(Forgotten: true), Cancellation));
        var whileForgotten = await harness.SearchAsync(query);
        await harness.InAsync(services => services.GetRequiredService<Memories>().UpdateItemAsync(memory.Id, item.Id, new UpdateMemoryItemRequest(Forgotten: false), Cancellation));
        var again = await harness.SearchAsync(query);

        forgotten.Value.Forgotten.Should().BeTrue();
        whileForgotten.Value.Should().BeEmpty();
        again.Value.Should().ContainSingle().Which.Id.Should().Be(item.Id);
    }

    [Fact]
    public async Task With_isolation_per_user__one_end_user_s_facts_are_not_recalled_for_another__a_shared_memory_recalls_them_for_all()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var isolated = await harness.MemoryAsync(new MemoryRequest("Allergies") { Isolation = MemoryIsolations.PerUser });
        var shared = await harness.MemoryAsync(new MemoryRequest("Team notes"));
        Verbatim(harness, MemoryTypes.Semantic);
        foreach (var memory in new[] { isolated.Id, shared.Id })
        {
            await harness.WriteAsync(memory, Said("Allergic to peanuts.", endUser: "ana"));
            await harness.WriteAsync(memory, Said("Allergic to shellfish.", endUser: "ben"));
            await harness.ExtractAsync(memory);
        }

        async Task<IReadOnlyList<string>> AllergiesAsync(Guid memory, string? endUser, bool match = false) =>
            [.. (await harness.SearchAsync(new MemoryQuery([memory], "allergic") { Types = [MemoryTypes.Semantic], EndUser = endUser, MatchEndUser = match })).Value.Select(hit => hit.Content).Order(StringComparer.Ordinal)];

        (await AllergiesAsync(isolated.Id, "ana")).Should().Equal("Allergic to peanuts.");
        (await AllergiesAsync(isolated.Id, "ben")).Should().Equal("Allergic to shellfish.");
        (await AllergiesAsync(isolated.Id, null)).Should().BeEmpty("an anonymous search sees only what is about no one");
        (await AllergiesAsync(shared.Id, "ana")).Should().Equal("Allergic to peanuts.", "Allergic to shellfish.");
        (await AllergiesAsync(shared.Id, "ana", match: true)).Should().Equal("Allergic to peanuts.");
    }

    [Fact]
    public async Task A_search__filters_by_type__time__agent_and_session__and_finds_raw_messages_as_a_type_of_their_own()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync(new MemoryRequest("Diary") { Types = [MemoryTypes.Raw, MemoryTypes.Semantic, MemoryTypes.Episodic] });
        Verbatim(harness, MemoryTypes.Semantic, MemoryTypes.Episodic);
        await harness.WriteAsync(memory.Id, Said("Visited the museum of trains.", session: "s1", at: _monday));
        await harness.WriteAsync(memory.Id, Said("Visited the museum of trams.", session: "s2", at: _monday.AddDays(3), agent: "guide"));
        await harness.ExtractAsync(memory.Id);

        async Task<IReadOnlyList<(string Type, string Content)>> FindAsync(Func<MemoryQuery, MemoryQuery> narrowed) =>
            [.. (await harness.SearchAsync(narrowed(new MemoryQuery([memory.Id], "museum visited") { EndUser = "dana", TopN = 20 }))).Value.Select(hit => (hit.Type, hit.Content)).Order()];

        (await FindAsync(query => query with { Types = [MemoryTypes.Raw] })).Should().Equal((MemoryTypes.Raw, "Visited the museum of trains."), (MemoryTypes.Raw, "Visited the museum of trams."));
        (await FindAsync(query => query with { Types = [MemoryTypes.Episodic] })).Select(hit => hit.Type).Should().AllBe(MemoryTypes.Episodic).And.HaveCount(2);
        (await FindAsync(query => query with { Types = [MemoryTypes.Semantic], From = _monday.AddDays(1) })).Should().Equal((MemoryTypes.Semantic, "Visited the museum of trams."));
        (await FindAsync(query => query with { Types = [MemoryTypes.Raw], To = _monday.AddHours(1) })).Should().Equal((MemoryTypes.Raw, "Visited the museum of trains."));
        (await FindAsync(query => query with { SessionId = "s2", Types = [MemoryTypes.Raw] })).Should().Equal((MemoryTypes.Raw, "Visited the museum of trams."));
        (await FindAsync(query => query with { AgentId = "guide", Types = [MemoryTypes.Semantic] })).Should().Equal((MemoryTypes.Semantic, "Visited the museum of trams."));
        (await FindAsync(query => query with { Types = [MemoryTypes.Procedural] })).Should().BeEmpty("the memory keeps no procedures");
        (await FindAsync(query => query with { TopN = 1 })).Should().ContainSingle();
    }

    [Fact]
    public async Task A_search__of_another_workspace_s_memory_finds_none__an_empty_text_or_unwritten_memory_finds_nothing__an_unknown_type_is_refused()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync(new MemoryRequest("Notes"));
        var unwritten = await harness.MemoryAsync(new MemoryRequest("Empty"));
        await harness.WriteAsync(memory.Id, Said("A note."));
        await harness.ExtractAsync(memory.Id);

        var elsewhere = await harness.SearchAsync(new MemoryQuery([memory.Id], "note"), WorkspaceId.New());
        var blank = await harness.SearchAsync(new MemoryQuery([memory.Id], "  "));
        var none = await harness.SearchAsync(new MemoryQuery([], "note"));
        var empty = await harness.SearchAsync(new MemoryQuery([unwritten.Id], "note"));
        var unknown = await harness.SearchAsync(new MemoryQuery([memory.Id], "note") { Types = ["dreams"] });

        elsewhere.Error.Code.Should().Be(MemoryErrors.NotFound);
        blank.Value.Should().BeEmpty();
        none.Value.Should().BeEmpty();
        empty.Value.Should().BeEmpty();
        unknown.Error.Should().BeOfType<ValidationError>().Which.Code.Should().Be(MemoryErrors.Invalid);
    }

    [Fact]
    public async Task Memories_of_two_embedding_models__are_searched_together__each_in_its_own_collection()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var small = await harness.MemoryAsync(new MemoryRequest("Small") { Types = [MemoryTypes.Raw] });
        var large = await harness.MemoryAsync(new MemoryRequest("Large") { Types = [MemoryTypes.Raw], EmbeddingModel = MemoryHarness.OtherEmbeddingModel });
        await harness.WriteAsync(small.Id, Said("Tea at four."));
        await harness.WriteAsync(large.Id, Said("Tea at five."));
        await harness.ExtractAsync(small.Id);
        await harness.ExtractAsync(large.Id);

        var hits = (await harness.SearchAsync(new MemoryQuery([small.Id, large.Id], "tea") { EndUser = "dana" })).Value;

        hits.Select(hit => hit.Memory).Should().BeEquivalentTo([small.Id, large.Id]);
        large.EmbeddingModel.Should().Be(MemoryHarness.OtherEmbeddingModel);
    }
}
