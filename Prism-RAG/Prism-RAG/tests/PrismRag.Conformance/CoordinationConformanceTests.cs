using System.Collections.Concurrent;
using System.Text;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Security;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Conformance;

/// <summary>
/// <c>TCK-LEASE</c>: what every <see cref="ILeaseProvider"/> must do. Derive one class per provider and supply a fixture.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the provider.</typeparam>
public abstract class LeaseProviderConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : LeaseProviderFixture
{
    private static readonly TimeSpan _ttl = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _pastTtl = TimeSpan.FromSeconds(3);

    private readonly string _resource = Unique("tck-lease");

    private ILeaseProvider Leases => Fixture.Leases;

    [Fact]
    public async Task Acquire__a_free_resource__grants_the_lease()
    {
        await using var lease = await Leases.TryAcquireAsync(_resource, _ttl, Cancellation);

        lease.Should().NotBeNull();
        lease!.Resource.Should().Be(_resource);
        lease.IsHeld.Should().BeTrue();
        lease.FencingToken.Should().BePositive();
    }

    [Fact]
    public async Task Acquire__a_held_resource__is_denied()
    {
        await using var first = await Leases.TryAcquireAsync(_resource, _ttl, Cancellation);

        var second = await Leases.TryAcquireAsync(_resource, _ttl, Cancellation);
        await using var other = await Leases.TryAcquireAsync(Unique("tck-lease"), _ttl, Cancellation);

        first.Should().NotBeNull();
        second.Should().BeNull();
        other.Should().NotBeNull("a lease on one resource says nothing about another");
    }

    [Fact]
    public async Task Acquire__after_the_lease_expired__grants_a_new_owner()
    {
        var first = await Leases.TryAcquireAsync(_resource, _ttl, Cancellation);

        await Fixture.ElapseAsync(_pastTtl, Cancellation);
        await using var second = await Leases.TryAcquireAsync(_resource, _ttl, Cancellation);

        second.Should().NotBeNull();
        second!.IsHeld.Should().BeTrue();
        first!.IsHeld.Should().BeFalse("its time ran out");
    }

    [Fact]
    public async Task FencingToken__grows_with_every_grant()
    {
        var tokens = new List<long>();
        for (var grant = 0; grant < 3; grant++)
        {
            var lease = await Leases.TryAcquireAsync(_resource, _ttl, Cancellation);
            tokens.Add(lease!.FencingToken);
            await lease.ReleaseAsync(Cancellation);
        }

        tokens.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Renew__by_the_owner__keeps_the_lease_beyond_its_first_term()
    {
        await using var lease = await Leases.TryAcquireAsync(_resource, _ttl, Cancellation);

        await Fixture.ElapseAsync(TimeSpan.FromSeconds(1), Cancellation);
        var renewed = await lease!.RenewAsync(TimeSpan.FromSeconds(6), Cancellation);
        await Fixture.ElapseAsync(TimeSpan.FromSeconds(2), Cancellation);

        renewed.Should().BeTrue();
        lease.IsHeld.Should().BeTrue();
        (await Leases.TryAcquireAsync(_resource, _ttl, Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task Renew__by_one_who_lost_the_lease__fails_and_leaves_the_new_owner_alone()
    {
        var first = await Leases.TryAcquireAsync(_resource, _ttl, Cancellation);
        await Fixture.ElapseAsync(_pastTtl, Cancellation);
        await using var second = await Leases.TryAcquireAsync(_resource, TimeSpan.FromSeconds(30), Cancellation);

        var renewed = await first!.RenewAsync(_ttl, Cancellation);
        await first.ReleaseAsync(Cancellation);

        renewed.Should().BeFalse();
        second!.IsHeld.Should().BeTrue("releasing a lease that was lost must not release the lease of the new owner");
        second.FencingToken.Should().BeGreaterThan(first.FencingToken);
    }

    [Fact]
    public async Task Release__frees_the_resource_at_once()
    {
        var first = await Leases.TryAcquireAsync(_resource, TimeSpan.FromMinutes(5), Cancellation);

        await first!.ReleaseAsync(Cancellation);
        await using var second = await Leases.TryAcquireAsync(_resource, _ttl, Cancellation);

        first.IsHeld.Should().BeFalse();
        second.Should().NotBeNull();
    }

    [Fact]
    public async Task Acquire__under_contention__grants_exactly_one()
    {
        var attempts = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => Leases.TryAcquireAsync(_resource, TimeSpan.FromMinutes(1), Cancellation), Cancellation)));

        attempts.Count(lease => lease is not null).Should().Be(1);
        await attempts.Single(lease => lease is not null)!.ReleaseAsync(Cancellation);
    }
}

/// <summary>
/// <c>TCK-BUS</c>: what every <see cref="IEventBus"/> must do. Derive one class per bus and supply a fixture.
/// Delivery may happen after the publish call returns, so every case waits for what it expects.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the bus.</typeparam>
public abstract class EventBusConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : EventBusFixture
{
    private readonly string _type = Unique("tck.event");

    private IEventBus Bus => Fixture.Bus;

    [Fact]
    public async Task Publish__reaches_every_subscription()
    {
        var first = new ConcurrentBag<IntegrationEvent>();
        var second = new ConcurrentBag<IntegrationEvent>();
        await using var one = Bus.Subscribe(Unique("tck-first"), Collect(first));
        await using var two = Bus.Subscribe(Unique("tck-second"), Collect(second));
        var published = Event("1");

        await Bus.PublishAsync(published, Cancellation);

        await Eventually.BecomesTrueAsync(() => !first.IsEmpty && !second.IsEmpty, "both subscriptions to receive the event", cancellationToken: Cancellation);
        first.Should().Contain(received => received.Id == published.Id && received.Payload == published.Payload && received.Type == published.Type);
        second.Should().Contain(received => received.Id == published.Id);
    }

    [Fact]
    public async Task Publish__a_handler_that_fails__gets_the_event_again()
    {
        var attempts = 0;
        var handled = new ConcurrentBag<string>();
        await using var subscription = Bus.Subscribe(Unique("tck-retry"), (received, _) =>
        {
            if (received.Type != _type)
            {
                return Task.CompletedTask;
            }

            if (Interlocked.Increment(ref attempts) == 1)
            {
                throw new InvalidOperationException("The first attempt fails.");
            }

            handled.Add(received.Id);
            return Task.CompletedTask;
        });
        var published = Event("1");

        await Bus.PublishAsync(published, Cancellation);

        await Eventually.BecomesTrueAsync(() => !handled.IsEmpty, "the event to be delivered again after the handler failed", TimeSpan.FromSeconds(30), Cancellation);
        handled.Should().Contain(published.Id);
        attempts.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Publish__two_handlers_on_one_subscription__share_the_events()
    {
        const int Events = 20;
        var name = Unique("tck-shared");
        var first = new ConcurrentBag<IntegrationEvent>();
        var second = new ConcurrentBag<IntegrationEvent>();
        await using var one = Bus.Subscribe(name, Collect(first));
        await using var two = Bus.Subscribe(name, Collect(second));

        var ids = new List<string>();
        for (var index = 0; index < Events; index++)
        {
            var published = Event(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ids.Add(published.Id);
            await Bus.PublishAsync(published, Cancellation);
        }

        await Eventually.BecomesTrueAsync(
            () => first.Select(received => received.Id).Concat(second.Select(received => received.Id)).Distinct().Count() == Events,
            "every event to reach the subscription",
            cancellationToken: Cancellation);
        first.Select(received => received.Id).Intersect(second.Select(received => received.Id)).Should().BeEmpty("an event goes to one handler of a subscription, not to all of them");
        first.Concat(second).Select(received => received.Id).Should().BeEquivalentTo(ids);
    }

    [Fact]
    public async Task Subscribe__disposing_the_subscription__ends_it()
    {
        var received = new ConcurrentBag<IntegrationEvent>();
        var witness = new ConcurrentBag<IntegrationEvent>();
        var subscription = Bus.Subscribe(Unique("tck-ended"), Collect(received));
        await using var stays = Bus.Subscribe(Unique("tck-stays"), Collect(witness));

        await subscription.DisposeAsync();
        await Bus.PublishAsync(Event("1"), Cancellation);

        await Eventually.BecomesTrueAsync(() => !witness.IsEmpty, "the other subscription to receive the event", cancellationToken: Cancellation);
        received.Should().BeEmpty();
    }

    private IntegrationEvent Event(string number) => new()
    {
        Id = Unique($"evt-{number}"),
        Type = _type,
        OccurredAt = new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero),
        Payload = $$"""{"number":"{{number}}"}""",
        Workspace = WorkspaceId.New(),
    };

    // A bus may be shared with other tests, so a handler keeps only the events of this test.
    private Func<IntegrationEvent, CancellationToken, Task> Collect(ConcurrentBag<IntegrationEvent> into) => (received, _) =>
    {
        if (received.Type == _type)
        {
            into.Add(received);
        }

        return Task.CompletedTask;
    };
}

/// <summary>
/// <c>TCK-SECRET</c>: what every <see cref="ISecretStore"/> must do. Derive one class per store and supply a fixture.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the store.</typeparam>
public abstract class SecretStoreConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : SecretStoreFixture
{
    private readonly WorkspaceId _workspace = WorkspaceId.New();

    private ISecretStore Secrets => Fixture.Secrets;

    [Theory]
    [InlineData("sk-test-0123456789abcdef")]
    [InlineData("")]
    [InlineData("pässwörd with spaces, 密码 and a line\nbreak")]
    public async Task Store_then_reveal__returns_the_value(string value)
    {
        var reference = await Secrets.StoreAsync(SecretScope.ForWorkspace(_workspace), "api-key", value, Cancellation);

        reference.IsEmpty.Should().BeFalse();
        (await Secrets.RevealAsync(reference, Cancellation)).Should().Be(value);
    }

    [Fact]
    public async Task Store__keeps_nothing_as_plaintext()
    {
        const string Value = "the-plaintext-must-not-be-found-0123456789";

        var reference = await Secrets.StoreAsync(SecretScope.Platform, "provider-key", Value, Cancellation);

        reference.Value.Should().NotContain(Value, "a reference is stored in tables and shown in logs");
        var payloads = await Fixture.ReadStoredPayloadsAsync(Cancellation);
        Assert.SkipWhen(payloads is null, "The fixture cannot read what the store holds at rest.");
        payloads.Should().NotBeEmpty();
        payloads.Should().OnlyContain(payload => !Encoding.UTF8.GetString(payload).Contains(Value) && !Encoding.Unicode.GetString(payload).Contains(Value));
    }

    [Fact]
    public async Task Delete_then_reveal__fails_permanently()
    {
        var reference = await Secrets.StoreAsync(SecretScope.ForWorkspace(_workspace), "short-lived", "value", Cancellation);

        await Secrets.DeleteAsync(reference, Cancellation);
        await Secrets.DeleteAsync(reference, Cancellation);

        await FluentActions.Awaiting(() => Secrets.RevealAsync(reference, Cancellation)).Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task RotateKeys__keeps_old_secrets_readable()
    {
        var before = await Secrets.StoreAsync(SecretScope.ForWorkspace(_workspace), "before", "stored before the rotation", Cancellation);

        await Secrets.RotateKeysAsync(Cancellation);
        var after = await Secrets.StoreAsync(SecretScope.ForWorkspace(_workspace), "after", "stored after the rotation", Cancellation);
        await Secrets.RotateKeysAsync(Cancellation);

        (await Secrets.RevealAsync(before, Cancellation)).Should().Be("stored before the rotation");
        (await Secrets.RevealAsync(after, Cancellation)).Should().Be("stored after the rotation");
    }

    [Fact]
    public async Task Store__the_same_name_in_two_scopes__is_two_secrets()
    {
        var other = WorkspaceId.New();

        var mine = await Secrets.StoreAsync(SecretScope.ForWorkspace(_workspace), "api-key", "mine", Cancellation);
        var theirs = await Secrets.StoreAsync(SecretScope.ForWorkspace(other), "api-key", "theirs", Cancellation);
        var platform = await Secrets.StoreAsync(SecretScope.Platform, "api-key", "platform", Cancellation);
        await Secrets.DeleteAsync(mine, Cancellation);

        new[] { mine, theirs, platform }.Should().OnlyHaveUniqueItems();
        (await Secrets.RevealAsync(theirs, Cancellation)).Should().Be("theirs");
        (await Secrets.RevealAsync(platform, Cancellation)).Should().Be("platform");
    }

    [Fact]
    public async Task Store__the_same_name_twice__keeps_both_values_readable_by_their_references()
    {
        var first = await Secrets.StoreAsync(SecretScope.ForWorkspace(_workspace), "rotated", "first", Cancellation);
        var second = await Secrets.StoreAsync(SecretScope.ForWorkspace(_workspace), "rotated", "second", Cancellation);

        (await Secrets.RevealAsync(second, Cancellation)).Should().Be("second");
        if (first != second)
        {
            (await Secrets.RevealAsync(first, Cancellation)).Should().Be("first");
        }
    }
}
