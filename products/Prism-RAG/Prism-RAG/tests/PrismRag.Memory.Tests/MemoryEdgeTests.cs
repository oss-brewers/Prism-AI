using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Memory.Application;
using PrismRag.Memory.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Memory.Tests;

/// <summary>The refusals and edges of the memory service and its application layer: unknown memories, invalid input, empty searches, paging.</summary>
[Trait("Category", "Component")]
public sealed class MemoryEdgeTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static PageRequest Page(int limit, string? cursor = null) => new(limit, cursor, [], new Dictionary<string, string>(), false);

    [Fact]
    public async Task A_write_to_an_unknown_memory__is_not_found__and_invalid_messages_are_refused_with_each_problem()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync();

        var unknown = await harness.InAsync(services => services.GetRequiredService<IMemoryService>().WriteAsync(IdFactory.System.NewGuid(), [new MemoryMessageInput(MemoryRoles.User, "Hello.")], Cancellation));
        var none = await harness.InAsync(services => services.GetRequiredService<IMemoryService>().WriteAsync(memory.Id, [], Cancellation));
        var invalid = await harness.InAsync(services => services.GetRequiredService<IMemoryService>().WriteAsync(memory.Id,
            [
                null!,
                new MemoryMessageInput("system", "Hello."),
                new MemoryMessageInput(MemoryRoles.User, " "),
                new MemoryMessageInput(MemoryRoles.User, "Hello.") { EndUser = new string('u', 300) },
            ], Cancellation));

        unknown.Error.Code.Should().Be(MemoryErrors.NotFound);
        none.Error.Should().BeOfType<ValidationError>().Which.Errors.Keys.Should().Equal("messages");
        invalid.Error.Should().BeOfType<ValidationError>().Which.Errors.Keys
            .Should().Equal("messages[0]", "messages[1].role", "messages[2].content", "messages[3]");
    }

    [Fact]
    public async Task A_search__refuses_an_unknown_type__answers_nothing_without_text__and_does_not_find_an_unknown_memory()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync();

        var type = await harness.SearchAsync(new MemoryQuery([memory.Id], "tea") { Types = ["dreams"] });
        var blank = await harness.SearchAsync(new MemoryQuery([memory.Id], "  "));
        var unknown = await harness.SearchAsync(new MemoryQuery([memory.Id, IdFactory.System.NewGuid()], "tea"));
        var empty = await harness.SearchAsync(new MemoryQuery([memory.Id], "tea"));
        var nothing = await harness.SearchAsync(new MemoryQuery(null!, null!));

        type.Error.Should().BeOfType<ValidationError>();
        blank.Value.Should().BeEmpty();
        unknown.Error.Code.Should().Be(MemoryErrors.NotFound);
        empty.Value.Should().BeEmpty("a memory that never held a message has no records");
        nothing.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task The_application__does_not_find_an_unknown_memory__in_any_operation()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var id = IdFactory.System.NewGuid();

        var results = await harness.InAsync(async services =>
        {
            var memories = services.GetRequiredService<Memories>();
            return new Error?[]
            {
                (await memories.GetAsync(id, Cancellation)).Error,
                (await memories.UpdateAsync(id, new MemoryRequest("Renamed"), Cancellation)).Error,
                (await memories.DeleteAsync(id, Cancellation)).Error,
            };
        });

        results.Should().OnlyContain(error => error != null && error.Code == MemoryErrors.NotFound);
    }

    [Fact]
    public async Task An_update__refuses_a_model_that_is_not_an_embedding_model__or_not_a_reference__and_an_invalid_name()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync();

        var (chat, written, name) = await harness.InAsync(async services =>
        {
            var memories = services.GetRequiredService<Memories>();
            return (
                (await memories.UpdateAsync(memory.Id, new MemoryRequest("Memory") { EmbeddingModel = "chat@main@scripted" }, Cancellation)).Error,
                (await memories.UpdateAsync(memory.Id, new MemoryRequest("Memory") { EmbeddingModel = "not a model" }, Cancellation)).Error,
                (await memories.UpdateAsync(memory.Id, new MemoryRequest(" "), Cancellation)).Error);
        });

        chat.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("embeddingModel");
        written.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("embeddingModel");
        name.Should().BeOfType<ValidationError>();
    }

    [Fact]
    public async Task A_smaller_size_limit__makes_room_at_once__by_scheduling_an_extraction()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync(new MemoryRequest("Memory") { Types = [MemoryTypes.Raw] });
        var text = new string('x', 40_000);
        await harness.WriteAsync(memory.Id, new MemoryMessageInput(MemoryRoles.User, text), new MemoryMessageInput(MemoryRoles.Assistant, text));

        var updated = await harness.InAsync(services => services.GetRequiredService<Memories>().UpdateAsync(memory.Id, new MemoryRequest("Memory") { Types = [MemoryTypes.Raw], SizeLimitBytes = 64 * 1024 }, Cancellation));
        var outcome = await harness.ExtractAsync(memory.Id);
        var after = await harness.InAsync(services => services.GetRequiredService<Memories>().GetAsync(memory.Id, Cancellation));

        updated.IsSuccess.Should().BeTrue(updated.IsFailure ? updated.Error.Message : null);
        outcome.Should().NotBeNull();
        after.Value.SizeBytes.Should().BeLessThanOrEqualTo(64 * 1024, "the oldest messages are forgotten until the memory fits");
    }

    [Fact]
    public async Task The_messages_of_a_memory__are_paged_with_a_cursor__and_a_cursor_that_is_not_one_starts_at_the_first()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync();
        await harness.WriteAsync(memory.Id, new MemoryMessageInput(MemoryRoles.User, "One."), new MemoryMessageInput(MemoryRoles.Assistant, "Two."), new MemoryMessageInput(MemoryRoles.User, "Three."));

        var (first, second, garbled) = await harness.InAsync(async services =>
        {
            var memories = services.GetRequiredService<Memories>();
            var page = (await memories.MessagesAsync(memory.Id, Page(2), Cancellation)).Value;
            var next = (await memories.MessagesAsync(memory.Id, Page(2, page.NextCursor), Cancellation)).Value;
            var wrong = (await memories.MessagesAsync(memory.Id, Page(2, Cursors.Encode("x")), Cancellation)).Value;
            return (page, next, wrong);
        });

        first.Items.Should().HaveCount(2);
        first.NextCursor.Should().NotBeNull();
        second.Items.Should().ContainSingle();
        second.NextCursor.Should().BeNull();
        garbled.Items.Select(message => message.Id).Should().Equal(first.Items.Select(message => message.Id));
    }

    [Fact]
    public async Task A_memory__is_created_only_by_a_user_in_a_workspace()
    {
        await using var harness = await MemoryHarness.CreateAsync();

        Result<MemoryDto> created;
        using (WorkspaceScope.Begin(harness.Workspace))
        {
            await using var scope = harness.Provider.CreateAsyncScope();
            created = await scope.ServiceProvider.GetRequiredService<Memories>().CreateAsync(new MemoryRequest("Memory"), Cancellation);
        }

        created.Error.Code.Should().Be(PermissionErrorCodes.Forbidden);
    }

    [Fact]
    public void The_instant_of_a_hit__is_read_in_every_form_a_store_gives_it()
    {
        var instant = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

        MemoryService.Instant(instant).Should().Be(instant);
        MemoryService.Instant(new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Unspecified)).Should().Be(instant);
        MemoryService.Instant(System.Text.Json.JsonSerializer.SerializeToElement(instant)).Should().Be(instant);
        MemoryService.Instant(System.Text.Json.JsonSerializer.SerializeToElement("not a time")).Should().BeNull();
        MemoryService.Instant(System.Text.Json.JsonSerializer.SerializeToElement(7)).Should().BeNull();
        MemoryService.Instant("2026-11-30T10:00:00").Should().Be(instant);
        MemoryService.Instant("yesterday").Should().BeNull();
        MemoryService.Instant(null).Should().BeNull();
    }

    [Fact]
    public async Task A_search_through_the_application__passes_on_a_refused_type__and_an_empty_embedding_asks_nothing()
    {
        await using var harness = await MemoryHarness.CreateAsync();
        var memory = await harness.MemoryAsync();

        var (refused, vectors) = await harness.InAsync(async services =>
        {
            var held = await services.GetRequiredService<Infrastructure.MemoryDbContext>().Memories.FindAsync([memory.Id], Cancellation);
            return (
                (await services.GetRequiredService<Memories>().SearchAsync(memory.Id, new MemorySearchRequest("tea") { Types = ["dreams"] }, Cancellation)).Error,
                await services.GetRequiredService<MemoryIndex>().EmbedAsync(held!, [], PrismRag.Abstractions.Models.ModelLane.Interactive, Cancellation));
        });

        refused.Should().BeOfType<ValidationError>();
        vectors.Should().BeEmpty();
    }
}
