using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Memory.Application;
using PrismRag.Memory.Contracts;
using PrismRag.Memory.Infrastructure;

namespace PrismRag.Memory.Tests;

/// <summary>The extraction of items from a memory's messages (FR-MEM-002, FR-MEM-005, FR-MEM-006), with a scripted model.</summary>
[Trait("Category", "Component")]
public sealed class MemoryExtractionTests
{
    private static readonly DateTimeOffset _yesterday = new(2026, 12, 2, 18, 0, 0, TimeSpan.Zero);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static MemoryMessageInput User(string content, string? endUser = "dana", string? session = "s1", DateTimeOffset? at = null) =>
        new(MemoryRoles.User, content) { EndUser = endUser, SessionId = session, AgentId = "concierge", At = at ?? _yesterday };

    private static async Task<List<MemoryItemDto>> ItemsAsync(MemoryHarness harness, Guid memory) =>
        await harness.InAsync(async services => (await services.GetRequiredService<MemoryDbContext>().Items.AsNoTracking().Where(item => item.MemoryId == memory).OrderBy(item => item.Type).ToListAsync(Cancellation)).Select(item => item.ToDto()).ToList());

    [Fact]
    public async Task Semantic_episodic_and_procedural_items__are_extracted_from_a_conversation__with_their_sources_and_tags()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync();
        harness.Chat.Items[MemoryTypes.Semantic] = [ExtractingChatClient.Item("Dana prefers green tea to coffee.", [1])];
        harness.Chat.Items[MemoryTypes.Episodic] = [ExtractingChatClient.Item("Dana moved to Leeds.", [3], "2026-12-02")];
        harness.Chat.Items[MemoryTypes.Procedural] = [ExtractingChatClient.Item("When booking Dana's trains: 1. choose a window seat; 2. apply the railcard.", [4, 9])];
        var written = await harness.WriteAsync(memory.Id,
            User("Hi, I'm Dana. I prefer green tea to coffee."),
            new MemoryMessageInput(MemoryRoles.Assistant, "Noted, Dana.") { EndUser = "dana", SessionId = "s1", AgentId = "concierge", At = _yesterday },
            User("On 2 December I moved to Leeds."),
            User("When you book my trains, always choose a window seat and use the railcard."));

        var outcome = await harness.ExtractAsync(memory.Id);

        outcome.Should().Be(JobOutcome.Completed);
        var items = await ItemsAsync(harness, memory.Id);
        items.Select(item => item.Type).Should().Equal(MemoryTypes.Episodic, MemoryTypes.Procedural, MemoryTypes.Semantic);
        items.Should().AllSatisfy(item => (item.EndUser, item.AgentId, item.SessionId).Should().Be(("dana", "concierge", "s1")));
        items.Single(item => item.Type == MemoryTypes.Semantic).SourceMessageIds.Should().Equal(written.Messages[0]);
        items.Single(item => item.Type == MemoryTypes.Procedural).SourceMessageIds.Should().Equal([written.Messages[3]], "a source the messages do not have is left out");
        items.Single(item => item.Type == MemoryTypes.Episodic).At.Should().Be(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));
        items.Single(item => item.Type == MemoryTypes.Semantic).At.Should().Be(_yesterday, "an item without a date takes its messages'");

        // One request per type, the messages numbered in it, at the memory's temperature.
        var requests = harness.Chat.Requests.ToList();
        requests.Select(request => request.Type).Should().Equal(MemoryTypes.Semantic, MemoryTypes.Episodic, MemoryTypes.Procedural);
        requests[0].User.Should().Contain("[1] user (2026-12-02 18:00 UTC): Hi, I'm Dana.").And.Contain("[2] assistant").And.Contain("[4] user");
        requests[0].Temperature.Should().Be(0);
        (await harness.CountAsync($"SELECT count(*) FROM memory_messages WHERE memory_id = '{memory.Id}' AND extracted_at IS NOT NULL AND indexed_at IS NOT NULL")).Should().Be(4);
        (await harness.CountAsync($"SELECT count(*) FROM memory_items WHERE memory_id = '{memory.Id}' AND indexed_at IS NOT NULL")).Should().Be(3);
        var size = await harness.CountAsync($"SELECT (SELECT coalesce(sum(size_bytes), 0) FROM memory_messages) + (SELECT coalesce(sum(size_bytes), 0) FROM memory_items)");
        (await harness.CountAsync($"SELECT size_bytes FROM memories WHERE id = '{memory.Id}'")).Should().Be(size, "a memory counts the bytes of its messages and items");

        // Nothing waits, so a second run asks nothing.
        (await harness.ExtractAsync(memory.Id)).Should().Be(JobOutcome.Completed);
        harness.Chat.Requests.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_fact_extracted_again__the_same_once_normalised_or_as_similar_as_the_threshold__is_not_stored_twice()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync(new MemoryRequest("Preferences"));
        var cosine = MemoryExtractionJobHandler.Cosine(harness.Embeddings.Embed("The user really prefers green tea"), harness.Embeddings.Embed("The user prefers green tea."));
        cosine.Should().BeGreaterThanOrEqualTo(0.9, "the near duplicate is within the default threshold");

        harness.Chat.Items[MemoryTypes.Semantic] = [ExtractingChatClient.Item("The user prefers green tea.", [1])];
        var first = await harness.WriteAsync(memory.Id, User("I prefer green tea."));
        await harness.ExtractAsync(memory.Id);
        harness.Chat.Items[MemoryTypes.Semantic] = [ExtractingChatClient.Item("the user prefers GREEN tea!", [1]), ExtractingChatClient.Item("The user really prefers green tea", [1])];
        var second = await harness.WriteAsync(memory.Id, User("Green tea, really."));
        await harness.ExtractAsync(memory.Id);
        harness.Chat.Items[MemoryTypes.Semantic] = [ExtractingChatClient.Item("The user prefers green tea.", [1])];
        await harness.WriteAsync(memory.Id, User("I prefer green tea too.", endUser: "sam"));
        await harness.ExtractAsync(memory.Id);

        var items = await ItemsAsync(harness, memory.Id);
        items.Should().HaveCount(2, "another end user's fact is theirs");
        var dana = items.Single(item => item.EndUser == "dana");
        dana.Content.Should().Be("The user prefers green tea.");
        dana.SourceMessageIds.Should().Equal(first.Messages[0], second.Messages[0]);
        MemoryExtractionJobHandler.Normalise("  The user—prefers GREEN tea!! ").Should().Be("THE USER PREFERS GREEN TEA");
        MemoryExtractionJobHandler.Cosine([1, 0], [1]).Should().Be(0);
        MemoryExtractionJobHandler.Cosine([0, 0], [1, 0]).Should().Be(0);
    }

    [Fact]
    public async Task A_model_that_fails__leaves_the_raw_messages_searchable_and_waiting__and_the_job_is_tried_again()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync(new MemoryRequest("Preferences"));
        harness.Chat.Fails = true;
        await harness.WriteAsync(memory.Id, User("I prefer green tea."));

        var retried = await harness.ExtractAsync(memory.Id);
        var failed = await harness.ExtractAsync(memory.Id, attempt: 3);
        var raw = await harness.SearchAsync(new MemoryQuery([memory.Id], "green tea") { EndUser = "dana" });

        retried.Name.Should().Be(JobOutcome.Retry("x").Name);
        failed.Name.Should().Be(JobOutcome.Fail("x").Name, "the last attempt sets the job aside; the next write queues another");
        (await harness.CountAsync("SELECT count(*) FROM memory_messages WHERE extracted_at IS NULL")).Should().Be(1);
        (await harness.CountAsync("SELECT count(*) FROM memory_items")).Should().Be(0);
        raw.Value.Should().ContainSingle().Which.Type.Should().Be(MemoryTypes.Raw);

        harness.Chat.Fails = false;
        harness.Chat.Items[MemoryTypes.Semantic] = [ExtractingChatClient.Item("The user prefers green tea.", [1])];
        (await harness.ExtractAsync(memory.Id)).Should().Be(JobOutcome.Completed);
        (await ItemsAsync(harness, memory.Id)).Should().ContainSingle().Which.Content.Should().Be("The user prefers green tea.");
    }

    [Fact]
    public async Task A_custom_prompt_and_temperature__change_what_the_model_is_asked()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync(new MemoryRequest("Drinks")
        {
            Extraction = new MemoryExtractionRequest
            {
                Temperature = 0.7,
                Prompts = new Dictionary<string, MemoryPromptRequest> { [MemoryTypes.Semantic] = new("Note only the user's drinks.", "Drinks of these, as {type} items:") },
            },
        });
        harness.Chat.Items["custom"] = [ExtractingChatClient.Item("Drinks: green tea.", [1])];
        await harness.WriteAsync(memory.Id, User("I prefer green tea and I live in Leeds."));

        await harness.ExtractAsync(memory.Id);

        var request = harness.Chat.Requests.Should().ContainSingle().Subject;
        request.System.Should().Be("Note only the user's drinks.");
        request.User.Should().StartWith("Drinks of these, as semantic items:\n\n[1] user");
        request.Temperature.Should().BeApproximately(0.7f, 0.0001f);
        (await ItemsAsync(harness, memory.Id)).Should().ContainSingle().Which.Content.Should().Be("Drinks: green tea.");
    }

    [Fact]
    public async Task A_memory_over_its_limit__forgets_its_oldest_messages_until_it_is_within_it__and_their_records()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync(new MemoryRequest("Log") { Types = [MemoryTypes.Raw], SizeLimitBytes = 64 * 1024 });
        var written = new List<Guid>();
        for (var at = 0; at < 4; at++)
        {
            written.AddRange((await harness.WriteAsync(memory.Id, User($"note{at} " + new string((char)('a' + at), 20 * 1024), at: _yesterday.AddMinutes(at)))).Messages);
        }

        await harness.ExtractAsync(memory.Id);

        (await harness.CountAsync("SELECT count(*) FROM memory_messages")).Should().Be(3, "80 KiB less the oldest 20 KiB is within 64 KiB");
        (await harness.CountAsync($"SELECT count(*) FROM memory_messages WHERE id = '{written[0]}'")).Should().Be(0);
        (await harness.CountAsync($"SELECT size_bytes FROM memories WHERE id = '{memory.Id}'")).Should().Be(await harness.CountAsync("SELECT sum(size_bytes) FROM memory_messages"));
        (await harness.SearchAsync(new MemoryQuery([memory.Id], "note0") { EndUser = "dana", TopN = 10 })).Value.Select(hit => hit.Id).Should().NotContain(written[0]);
    }

    [Fact]
    public async Task A_memory_over_its_limit__forgets_its_items_with_its_messages_in_the_order_they_came__and_leaves_other_memories_alone()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var log = await harness.MemoryAsync(new MemoryRequest("Log") { Types = [MemoryTypes.Raw, MemoryTypes.Semantic], SizeLimitBytes = 64 * 1024 });
        var other = await harness.MemoryAsync(new MemoryRequest("Other") { Types = [MemoryTypes.Raw, MemoryTypes.Semantic] });
        harness.Chat.Items[MemoryTypes.Semantic] = [ExtractingChatClient.Item("Dana prefers green tea.", [1]), ExtractingChatClient.Item("Robin keeps bees.", [1])];
        var first = (await harness.WriteAsync(log.Id, User("I prefer green tea and Robin keeps bees."))).Messages.Single();
        await harness.WriteAsync(other.Id, User("I prefer green tea and Robin keeps bees.", at: _yesterday.AddDays(-1)));
        await harness.ExtractAsync(log.Id);
        await harness.ExtractAsync(other.Id);
        harness.Chat.Items.Clear();
        var later = harness.Clock.GetUtcNow().AddHours(1);
        var written = new List<Guid>();
        for (var at = 0; at < 4; at++)
        {
            written.AddRange((await harness.WriteAsync(log.Id, User($"note{at} " + new string((char)('a' + at), 20 * 1024), at: later.AddMinutes(at)))).Messages);
        }

        await harness.ExtractAsync(log.Id);

        (await harness.CountAsync($"SELECT count(*) FROM memory_items WHERE memory_id = '{log.Id}'")).Should().Be(0, "the items came before the notes");
        (await harness.CountAsync($"SELECT count(*) FROM memory_messages WHERE memory_id = '{log.Id}'")).Should().Be(3, "the first message, its items and the oldest note make up the excess");
        (await harness.CountAsync($"SELECT count(*) FROM memory_messages WHERE id IN ('{first}', '{written[0]}')")).Should().Be(0);
        (await harness.CountAsync($"SELECT size_bytes FROM memories WHERE id = '{log.Id}'")).Should().Be(await harness.CountAsync($"SELECT sum(size_bytes) FROM memory_messages WHERE memory_id = '{log.Id}'"));
        (await harness.CountAsync($"SELECT count(*) FROM memory_messages WHERE memory_id = '{other.Id}'")).Should().Be(1, "another memory's older message is not this one's to forget");
        (await harness.CountAsync($"SELECT count(*) FROM memory_items WHERE memory_id = '{other.Id}'")).Should().Be(2);
    }

    [Fact]
    public async Task A_memory_deleted_while_its_job_runs__ends_the_job__a_memory_changed_meanwhile_is_tried_again()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var deleted = await harness.MemoryAsync(new MemoryRequest("Deleted"));
        var changed = await harness.MemoryAsync(new MemoryRequest("Changed"));
        await harness.WriteAsync(deleted.Id, User("I prefer green tea."));
        await harness.WriteAsync(changed.Id, User("I prefer black tea."));
        harness.Chat.Answer = (_, user) =>
        {
            var target = user.Contains("green", StringComparison.Ordinal) ? $"DELETE FROM memories WHERE id = '{deleted.Id}'" : $"UPDATE memories SET name = 'Renamed' WHERE id = '{changed.Id}'";
            using var connection = new Npgsql.NpgsqlConnection(harness.Database);
            connection.Open();
            using var command = new Npgsql.NpgsqlCommand(target, connection);
            command.ExecuteNonQuery();
            return [ExtractingChatClient.Item("A preference.", [1])];
        };

        var ended = await harness.ExtractAsync(deleted.Id);

        ended.Should().Be(JobOutcome.Completed);
        await FluentActions.Awaiting(() => harness.ExtractAsync(changed.Id)).Should().ThrowAsync<DbUpdateConcurrencyException>("the retry policy tries the job again");
        (await harness.CountAsync($"SELECT count(*) FROM memory_messages WHERE memory_id = '{changed.Id}' AND extracted_at IS NULL")).Should().Be(1);
    }

    [Fact]
    public async Task A_memory_deleted_before_its_job__or_without_extracted_types__needs_no_model()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var raw = await harness.MemoryAsync(new MemoryRequest("Raw") { Types = [MemoryTypes.Raw] });
        await harness.WriteAsync(raw.Id, User("Just a note."));

        (await harness.ExtractAsync(raw.Id)).Should().Be(JobOutcome.Completed);
        (await harness.ExtractAsync(IdFactoryGuid())).Should().Be(JobOutcome.Completed);
        harness.Chat.Requests.Should().BeEmpty();
        (await harness.CountAsync("SELECT count(*) FROM memory_messages WHERE extracted_at IS NOT NULL AND indexed_at IS NOT NULL")).Should().Be(1);
    }

    [Fact]
    public void An_answer_that_is_no_JSON_or_has_no_items__holds_none__and_a_long_item_is_cut()
    {
        var message = new Domain.MemoryMessage { Id = IdFactoryGuid(), Content = "x", At = _yesterday };

        ItemExtractor.Parse(null, [message]).Should().BeEmpty();
        ItemExtractor.Parse("no json here", [message]).Should().BeEmpty();
        ItemExtractor.Parse("{not json}", [message]).Should().BeEmpty();
        ItemExtractor.Parse("""{"other":[]}""", [message]).Should().BeEmpty();
        ItemExtractor.Parse("""{"items":[{"content":" "},{"content":"ok"}]}""", []).Should().BeEmpty();
        var parsed = ItemExtractor.Parse("Here: ```json\n{\"items\":[{\"content\":\"" + new string('a', 5000) + "\",\"validFrom\":\"2026-01-01\",\"validTo\":\"never\"},{\"content\":\"\"},7]}\n```", [message]);
        var item = parsed.Should().ContainSingle().Subject;
        item.Content.Should().HaveLength(Domain.MemoryItem.MaximumContentLength);
        item.Sources.Should().Equal(message);
        (item.ValidFrom, item.ValidTo).Should().Be((new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), (DateTimeOffset?)null));
        ExtractionPrompts.Render("No placeholder.", "semantic", [message]).Should().Be("No placeholder.\n\n[1] user (2026-12-02 18:00 UTC): x");
    }

    private static Guid IdFactoryGuid() => SharedKernel.Ids.IdFactory.System.NewGuid();
}
