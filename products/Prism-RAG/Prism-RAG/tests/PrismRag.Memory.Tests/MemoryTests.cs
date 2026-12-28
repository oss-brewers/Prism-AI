using PrismRag.Memory.Application;
using PrismRag.Memory.Contracts;
using PrismRag.Memory.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using MemoryAggregate = PrismRag.Memory.Domain.Memory;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Memory.Tests;

/// <summary>A memory's rules (FR-MEM-001…005): its types, what is fixed once it holds messages, and its size limit.</summary>
[Trait("Category", "Unit")]
public sealed class MemoryTests
{
    private const long Largest = MemoryAggregate.DefaultSizeLimitBytes;

    private static readonly (string, int) _embedding = ("embed@main@scripted", 64);

    private static readonly DateTimeOffset _now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private static Result<MemoryAggregate> Create(MemoryRequest request, long largest = Largest) =>
        MemoryAggregate.Create(IdFactory.System.NewGuid(), TenantId.New(), TestSubjects.New(), request, _embedding, largest, _now);

    private static IReadOnlyList<string> Fields(Error error) => [.. ((ValidationError)error).Errors.Keys];

    [Fact]
    public void A_new_memory__keeps_raw_and_semantic__within_five_mebibytes__shared__and_private()
    {
        var memory = Create(new MemoryRequest(" Preferences ")).Value;

        memory.Name.Should().Be("Preferences");
        memory.Types.Should().Equal(MemoryTypes.Raw, MemoryTypes.Semantic);
        memory.SizeLimitBytes.Should().Be(5 * 1024 * 1024);
        memory.Isolation.Should().Be(MemoryIsolations.Shared);
        memory.SharingScope.Should().Be(SharingScope.Private);
        memory.ForgettingPolicy.Should().Be("fifo");
        memory.Locked.Should().BeFalse();
        memory.ExtractedTypes.Should().Equal(MemoryTypes.Semantic);
    }

    [Fact]
    public void The_raw_type__cannot_be_left_out__and_the_types_are_kept_in_their_order()
    {
        var withoutRaw = Create(new MemoryRequest("M") { Types = [MemoryTypes.Semantic] });
        var unknown = Create(new MemoryRequest("M") { Types = [MemoryTypes.Raw, "dreams"] });
        var ordered = Create(new MemoryRequest("M") { Types = [MemoryTypes.Procedural, MemoryTypes.Raw, MemoryTypes.Episodic, MemoryTypes.Raw] });

        withoutRaw.Error.Code.Should().Be(MemoryErrors.Invalid);
        ((ValidationError)withoutRaw.Error).Errors["types"].Should().ContainSingle().Which.Should().Contain("raw type is always kept");
        Fields(unknown.Error).Should().Equal("types");
        ordered.Value.Types.Should().Equal(MemoryTypes.Raw, MemoryTypes.Episodic, MemoryTypes.Procedural);
    }

    [Fact]
    public void The_embedding_model_and_the_types__are_fixed_once_it_holds_messages__the_chat_model_is_not()
    {
        var memory = Create(new MemoryRequest("M")).Value;
        memory.Replace(new MemoryRequest("M") { Types = MemoryTypes.All }, ("embed-large@main@scripted", 32), Largest, _now).IsSuccess.Should().BeTrue("nothing is fixed before the first message");
        memory.Append(2, _now).Should().Be(1);

        var types = memory.Replace(new MemoryRequest("M") { Types = [MemoryTypes.Raw] }, ("embed-large@main@scripted", 32), Largest, _now);
        var model = memory.Replace(new MemoryRequest("M") { Types = MemoryTypes.All }, _embedding, Largest, _now);
        var chat = memory.Replace(new MemoryRequest("Renamed") { Types = MemoryTypes.All, ChatModel = "gpt-4o@main@openai" }, ("embed-large@main@scripted", 32), Largest, _now);

        memory.Locked.Should().BeTrue();
        memory.Append(1, _now).Should().Be(3, "the places of messages follow one another");
        types.Error.Code.Should().Be(MemoryErrors.ConfigLocked);
        types.Error.Kind.Should().Be(ErrorKind.Conflict);
        types.Error.Message.Should().Contain("chat model can change at any time");
        model.Error.Code.Should().Be(MemoryErrors.ConfigLocked);
        chat.IsSuccess.Should().BeTrue();
        (memory.Name, memory.ChatModel, memory.EmbeddingModel, memory.EmbeddingDimensions).Should().Be(("Renamed", "gpt-4o@main@openai", "embed-large@main@scripted", 32));
    }

    [Theory]
    [InlineData(64L * 1024, true)]
    [InlineData(5L * 1024 * 1024, true)]
    [InlineData(64L * 1024 - 1, false)]
    [InlineData(5L * 1024 * 1024 + 1, false)]
    public void The_size_limit__is_from_64_kibibytes_to_the_largest_the_operator_allows(long limit, bool valid)
    {
        var created = Create(new MemoryRequest("M") { SizeLimitBytes = limit });

        created.IsSuccess.Should().Be(valid);
        if (!valid)
        {
            Fields(created.Error).Should().Equal("sizeLimitBytes");
        }
    }

    [Fact]
    public void An_operator_who_raises_the_largest_limit__allows_a_larger_memory__the_default_stays_five_mebibytes()
    {
        var raised = Create(new MemoryRequest("M") { SizeLimitBytes = 50L * 1024 * 1024 }, largest: 100L * 1024 * 1024);
        var byDefault = Create(new MemoryRequest("M"), largest: 100L * 1024 * 1024);
        var lowered = Create(new MemoryRequest("M"), largest: 1024 * 1024);

        raised.Value.SizeLimitBytes.Should().Be(50L * 1024 * 1024);
        byDefault.Value.SizeLimitBytes.Should().Be(5L * 1024 * 1024);
        lowered.Value.SizeLimitBytes.Should().Be(1024 * 1024);
        new MemoryOptions { MaximumSizeLimitBytes = 1 }.Problem().Should().Contain("MaximumSizeLimitBytes");
        new MemoryOptions { ExtractionBatch = 0 }.Problem().Should().Contain("ExtractionBatch");
        new MemoryOptions { DuplicateSimilarity = 2 }.Problem().Should().Contain("DuplicateSimilarity");
        new MemoryOptions().Problem().Should().BeNull();
    }

    [Theory]
    [InlineData(MemoryAggregate.MinimumSizeLimitBytes, 1, 0.0, true)]
    [InlineData(MemoryAggregate.MinimumSizeLimitBytes - 1, 1, 0.0, false)]
    [InlineData(Largest, 500, 1.0, true)]
    [InlineData(Largest, 501, 1.0, false)]
    [InlineData(Largest, 0, 1.0, false)]
    [InlineData(Largest, 40, -0.01, false)]
    [InlineData(Largest, 40, 1.01, false)]
    public void The_settings__allow_their_bounds_and_nothing_past_them(long largest, int batch, double similarity, bool valid) =>
        (new MemoryOptions { MaximumSizeLimitBytes = largest, ExtractionBatch = batch, DuplicateSimilarity = similarity }.Problem() is null).Should().Be(valid);

    [Fact]
    public void The_extraction_settings__keep_a_temperature_from_0_to_1_and_the_prompts_of_kept_types()
    {
        var memory = Create(new MemoryRequest("M")
        {
            Types = [MemoryTypes.Raw, MemoryTypes.Semantic],
            Extraction = new MemoryExtractionRequest
            {
                Temperature = 0.4,
                Prompts = new Dictionary<string, MemoryPromptRequest>
                {
                    [MemoryTypes.Semantic] = new("Keep only what the user likes."),
                    [MemoryTypes.Episodic] = new("Ignored: the memory does not keep episodes."),
                },
            },
        }).Value;
        var hot = Create(new MemoryRequest("M") { Extraction = new MemoryExtractionRequest { Temperature = 1.5 } });
        var raw = Create(new MemoryRequest("M") { Extraction = new MemoryExtractionRequest { Prompts = new Dictionary<string, MemoryPromptRequest> { [MemoryTypes.Raw] = new("No.") } } });
        var huge = Create(new MemoryRequest("M") { Extraction = new MemoryExtractionRequest { Prompts = new Dictionary<string, MemoryPromptRequest> { [MemoryTypes.Semantic] = new(new string('x', 8001)) } } });

        var dto = memory.ToDto(0, 0, ExtractionPrompts.Defaults);
        dto.Extraction.Temperature.Should().Be(0.4);
        dto.Extraction.Prompts.Keys.Should().Equal(MemoryTypes.Semantic);
        dto.Extraction.Prompts[MemoryTypes.Semantic].Should().Be(new MemoryPromptDto("Keep only what the user likes.", ExtractionPrompts.Defaults(MemoryTypes.Semantic).User, true));
        Fields(hot.Error).Should().Equal("extraction.temperature");
        Fields(raw.Error).Should().Equal("extraction.prompts.raw");
        Fields(huge.Error).Should().Equal("extraction.prompts.semantic");
    }

    [Fact]
    public void Names__isolation__sharing_and_the_chat_model__are_checked()
    {
        var failed = Create(new MemoryRequest(" ") { Isolation = "teams", SharingScope = "public", ChatModel = "gpt", Description = new string('d', 2001) });
        var shared = Create(new MemoryRequest("M") { Isolation = MemoryIsolations.PerUser, SharingScope = "workspace", Description = " For tea. " }).Value;

        Fields(failed.Error).Should().BeEquivalentTo("name", "description", "isolation", "sharingScope", "chatModel");
        (shared.Isolation, shared.SharingScope, shared.Description).Should().Be((MemoryIsolations.PerUser, SharingScope.Workspace, "For tea."));
        shared.Replace(new MemoryRequest("M"), _embedding, Largest, _now).IsSuccess.Should().BeTrue();
        shared.SharingScope.Should().Be(SharingScope.Workspace, "a scope left out keeps the memory's own");
    }

    [Fact]
    public void Its_size__grows_and_shrinks_but_never_below_nothing__and_its_excess_is_what_is_over_the_limit()
    {
        var memory = Create(new MemoryRequest("M") { SizeLimitBytes = 64 * 1024 }).Value;

        memory.Grow(64 * 1024 + 10);
        memory.Excess.Should().Be(10);
        memory.Grow(-20);
        memory.Excess.Should().Be(0);
        memory.Grow(-1_000_000);
        memory.SizeBytes.Should().Be(0);
        MemorySizes.Of("thé").Should().Be(4, "sizes are counted in UTF-8 bytes");
        FluentActions.Invoking(() => memory.Append(0, _now)).Should().Throw<ArgumentOutOfRangeException>();
    }
}

/// <summary>First in, first out (FR-MEM-004): what goes when a memory is over its limit.</summary>
[Trait("Category", "Unit")]
public sealed class ForgettingPolicyTests
{
    private static readonly DateTimeOffset _start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static HeldEntry Entry(int minutes, int size, bool message = true) => new(IdFactory.System.NewGuid(), message, _start.AddMinutes(minutes), size);

    [Fact]
    public void The_oldest__are_evicted_first__messages_and_items_together()
    {
        var oldest = Entry(1, 100, message: false);
        var older = Entry(2, 100);
        var newer = Entry(3, 100, message: false);

        var evicted = ForgettingPolicy.Evict([newer, older, oldest], 150);

        evicted.Should().Equal(oldest, older);
    }

    [Fact]
    public void Eviction__stops_once_the_excess_is_made_up__and_takes_nothing_without_one()
    {
        var entries = Enumerable.Range(0, 10).Select(minute => Entry(minute, 10)).ToList();

        ForgettingPolicy.Evict(entries, 25).Should().HaveCount(3, "two of 10 bytes make up 20 of the 25 over");
        ForgettingPolicy.Evict(entries, 20).Should().HaveCount(2);
        ForgettingPolicy.Evict(entries, 0).Should().BeEmpty();
        ForgettingPolicy.Evict(entries, 1000).Should().HaveCount(10, "at most what is held goes");
    }

    [Fact]
    public void At_the_same_instant__a_message_goes_before_an_item()
    {
        var item = Entry(5, 10, message: false);
        var message = Entry(5, 10);

        ForgettingPolicy.Evict([item, message], 5).Should().Equal(message);
    }
}
