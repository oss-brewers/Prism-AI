using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Operations;
using PrismRag.Models.Contracts;
using PrismRag.Models.Domain;
using PrismRag.Models.Gateway;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Models.Tests;

[Trait("Category", "Unit")]
public sealed class ModelGroupFailoverTests
{
    private static readonly ModelRef _group = ModelRef.ForGroup("support");
    private static readonly ModelRef _primary = new("m-1", "first", "acme");
    private static readonly ModelRef _secondary = new("m-2", "second", "acme");
    private static readonly ModelRef _tertiary = new("m-3", "third", "acme");

    private readonly FakeTimeProvider _time = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Primary_success__uses_the_primary()
    {
        using var primary = new ScriptedChatClient().Reply("From the primary.");
        using var secondary = new ScriptedChatClient();
        using var group = new ModelGroupFailoverChatClient(_group, [(_primary, primary), (_secondary, secondary)]);

        var response = await group.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        response.Text.Should().Be("From the primary.");
        secondary.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("rate-limited")]
    [InlineData("timeout")]
    public async Task Primary_unavailable__is_answered_by_the_secondary(string failure)
    {
        using var primary = new ScriptedChatClient().Throw(Failure(failure));
        using var secondary = new ScriptedChatClient().Reply("From the secondary.");
        using var group = new ModelGroupFailoverChatClient(_group, [(_primary, primary), (_secondary, secondary)]);

        var response = await group.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        response.Text.Should().Be("From the secondary.");
        secondary.Requests.Single().LastUserText.Should().Be("Hello.", "the secondary is asked the same");
    }

    [Fact]
    public async Task A_stream__fails_over_before_its_first_update()
    {
        using var primary = new ScriptedChatClient().Throw(new TransientPortException("down"));
        using var secondary = new ScriptedChatClient().ReplyStreaming("From ", "the secondary.");
        using var group = new ModelGroupFailoverChatClient(_group, [(_primary, primary), (_secondary, secondary)]);

        var text = string.Concat(await group.GetStreamingResponseAsync("Hello.", cancellationToken: Cancellation).Select(update => update.Text).ToListAsync(Cancellation));

        text.Should().Be("From the secondary.");
    }

    [Fact]
    public async Task No_failover__after_the_first_token()
    {
        using var primary = new BreaksAfterFirstUpdate();
        using var secondary = new ScriptedChatClient().ReplyStreaming("Never.");
        using var group = new ModelGroupFailoverChatClient(_group, [(_primary, primary), (_secondary, secondary)]);
        var seen = new List<string>();

        var reading = async () =>
        {
            await foreach (var update in group.GetStreamingResponseAsync("Hello.", cancellationToken: Cancellation))
            {
                seen.Add(update.Text);
            }
        };

        await reading.Should().ThrowAsync<TransientPortException>();
        seen.Should().Equal("Begun");
        secondary.Requests.Should().BeEmpty("the caller has seen the primary's answer begin");
    }

    [Fact]
    public async Task All_fail__throws_the_last_error()
    {
        using var primary = new ScriptedChatClient().Throw(new TransientPortException("first is down"));
        using var secondary = new ScriptedChatClient().Throw(new ThrottledPortException("second is limiting", TimeSpan.FromSeconds(4)));
        using var tertiary = new ScriptedChatClient().Throw(new TimeoutPortException("third is too slow"));
        using var group = new ModelGroupFailoverChatClient(_group, [(_primary, primary), (_secondary, secondary), (_tertiary, tertiary)]);

        var calling = () => group.GetResponseAsync("Hello.", cancellationToken: Cancellation);
        var streaming = async () => await group.GetStreamingResponseAsync("Hello.", cancellationToken: Cancellation).ToListAsync(Cancellation);

        (await calling.Should().ThrowAsync<TimeoutPortException>()).WithMessage("third is too slow");
        primary.Throw(new TransientPortException("first is down"));
        secondary.Throw(new TransientPortException("second is down"));
        tertiary.Throw(new ThrottledPortException("third is limiting", TimeSpan.FromSeconds(2)));
        (await streaming.Should().ThrowAsync<ThrottledPortException>()).WithMessage("third is limiting");
    }

    [Fact]
    public async Task A_refused_request__is_not_failed_over()
    {
        using var primary = new ScriptedChatClient().Throw(new AuthenticationPortException("refused"));
        using var secondary = new ScriptedChatClient().Reply("Never.");
        using var group = new ModelGroupFailoverChatClient(_group, [(_primary, primary), (_secondary, secondary)]);

        var calling = () => group.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        await calling.Should().ThrowAsync<AuthenticationPortException>();
        secondary.Requests.Should().BeEmpty("the next member would be refused the same request");
    }

    [Fact]
    public async Task A_cancelled_call__is_not_failed_over()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var primary = new ScriptedChatClient().Throw(new TransientPortException("down"));
        using var secondary = new ScriptedChatClient().Reply("Never.");
        using var group = new ModelGroupFailoverChatClient(_group, [(_primary, primary), (_secondary, secondary)]);

        var calling = () => group.GetResponseAsync("Hello.", cancellationToken: cancelled.Token);

        await calling.Should().ThrowAsync<Exception>();
        secondary.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task The_failover_event__is_recorded_in_usage()
    {
        using var channel = GatewayKit.Channel();
        using var primary = new ScriptedChatClient(_time).Throw(new TransientPortException("down"));
        using var secondary = new ScriptedChatClient(_time).Reply("From the secondary.");
        using var group = new ModelGroupFailoverChatClient(_group,
        [
            (_primary, new UsageMeteringChatClient(primary, Context(_primary), channel, _time, failsOver: true)),
            (_secondary, new UsageMeteringChatClient(secondary, Context(_secondary), channel, _time, failsOver: false)),
        ]);

        await group.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        var records = GatewayKit.Drain(channel);
        records.Select(record => (record.Model, record.Instance, record.Outcome)).Should().Equal(
            ("m-1", "first", UsageOutcome.FailedOver),
            ("m-2", "second", UsageOutcome.Succeeded));
    }

    [Fact]
    public async Task The_last_members_failure__is_recorded_as_a_failure()
    {
        using var channel = GatewayKit.Channel();
        using var primary = new ScriptedChatClient(_time).Throw(new TransientPortException("down"));
        using var secondary = new ScriptedChatClient(_time).Throw(new TransientPortException("down too"));
        using var group = new ModelGroupFailoverChatClient(_group,
        [
            (_primary, new UsageMeteringChatClient(primary, Context(_primary), channel, _time, failsOver: true)),
            (_secondary, new UsageMeteringChatClient(secondary, Context(_secondary), channel, _time, failsOver: false)),
        ]);

        var calling = () => group.GetStreamingResponseAsync("Hello.", cancellationToken: Cancellation).ToListAsync(Cancellation).AsTask();

        await calling.Should().ThrowAsync<TransientPortException>();
        GatewayKit.Drain(channel).Select(record => record.Outcome).Should().Equal(UsageOutcome.FailedOver, UsageOutcome.Failed);
    }

    [Fact]
    public void A_group__has_a_member_and_names_itself()
    {
        var making = () => new ModelGroupFailoverChatClient(_group, []);

        making.Should().Throw<ArgumentException>();
        using var member = new ScriptedChatClient();
        using var group = new ModelGroupFailoverChatClient(_group, [(_primary, member)]);
        group.GetService<ChatClientMetadata>()!.DefaultModelId.Should().Be("support@workspace@group");
        group.Members.Should().Equal(_primary);
    }

    private static Exception Failure(string kind) => kind switch
    {
        "rate-limited" => new ThrottledPortException("limiting", TimeSpan.FromSeconds(3)),
        "timeout" => new TimeoutPortException("too slow"),
        _ => new TransientPortException("down"),
    };

    private static ModelCallContext Context(ModelRef model) => GatewayKit.Context() with { Model = model };

    /// <summary>A member whose stream begins, then fails as a provider that went down.</summary>
    private sealed class BreaksAfterFirstUpdate : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, "Begun");
            throw new TransientPortException("The provider went down mid-answer.");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

[Trait("Category", "Unit")]
public sealed class ModelGroupRulesTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static ModelGroup Group(params string[] members) =>
        ModelGroup.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), "support", null, members, _now).Value;

    [Fact]
    public void A_group__keeps_its_members_in_order_and_is_named_as_a_model()
    {
        var group = Group("b@one@acme", "a@two@acme");

        group.Members.Select(member => member.ToString()).Should().Equal("b@one@acme", "a@two@acme");
        group.Reference.ToString().Should().Be("support@workspace@group");
        ModelRef.Parse("support@workspace@group").IsGroup.Should().BeTrue();
        ModelRef.Parse("support@main@openai").IsGroup.Should().BeFalse();
    }

    [Theory]
    [InlineData("", "a@one@acme")]
    [InlineData("has@at", "a@one@acme")]
    [InlineData("ok", "not-a-reference")]
    [InlineData("ok", "other@workspace@group")]
    public void An_invalid_group__is_refused(string name, string member)
    {
        var created = ModelGroup.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), name, null, [member], _now);

        created.IsFailure.Should().BeTrue();
        created.Error.Code.Should().Be(ModelsErrorCodes.Invalid);
    }

    [Fact]
    public void Members__are_one_to_ten_and_named_once()
    {
        ModelGroup.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), "g", null, [], _now).IsFailure.Should().BeTrue();
        ModelGroup.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), "g", null, [.. Enumerable.Range(0, 11).Select(index => $"m{index}@one@acme")], _now).IsFailure.Should().BeTrue();
        ModelGroup.Create(IdFactory.System.NewGuid(), WorkspaceId.New(IdFactory.System), "g", null, ["a@one@acme", "a@one@acme"], _now).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void A_member__is_added_where_asked_and_removed_but_never_the_last()
    {
        var group = Group("a@one@acme");

        group.AddMember("b@one@acme", 0, _now).IsSuccess.Should().BeTrue();
        group.AddMember("c@one@acme", null, _now).IsSuccess.Should().BeTrue();
        group.AddMember("c@one@acme", null, _now).IsFailure.Should().BeTrue("a member is named once");
        group.AddMember("d@one@acme", 9, _now).IsFailure.Should().BeTrue("the position is past the end");
        group.Members.Select(member => member.Model).Should().Equal("b", "a", "c");

        group.RemoveMember("a@one@acme", _now).IsSuccess.Should().BeTrue();
        group.RemoveMember("a@one@acme", _now).Error.Code.Should().Be(ModelsErrorCodes.ModelNotFound);
        group.RemoveMember("b@one@acme", _now).IsSuccess.Should().BeTrue();
        group.RemoveMember("c@one@acme", _now).IsFailure.Should().BeTrue("the last member stays");
    }

    [Fact]
    public void An_update__renames_and_reorders()
    {
        var group = Group("a@one@acme", "b@one@acme");

        group.Update("renamed", "For support.", ["b@one@acme", "a@one@acme"], _now.AddMinutes(1)).IsSuccess.Should().BeTrue();

        group.Name.Should().Be("renamed");
        group.Description.Should().Be("For support.");
        group.Members.Select(member => member.Model).Should().Equal("b", "a");
        group.UpdatedAt.Should().Be(_now.AddMinutes(1));
        group.Update(null, new string('x', 501), null, _now).IsFailure.Should().BeTrue();
    }
}
