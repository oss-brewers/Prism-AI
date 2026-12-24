using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Cache.Redis.Tests;

/// <summary>A Valkey server in a container, the image the Standard profile's <c>valkey</c> service runs.</summary>
public sealed class ValkeyServer : IAsyncLifetime
{
    /// <summary>The image, pinned.</summary>
    public const string Image = "valkey/valkey:8.1";

    private readonly IContainer _container = new ContainerBuilder(Image)
        .WithPortBinding(6379, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("valkey-cli", "ping"))
        .Build();

    /// <summary>The settings of a connection to the server, with a key prefix of its own.</summary>
    public RedisOptions Options(string? prefix = null) => new()
    {
        Configuration = $"{_container.Hostname}:{_container.GetMappedPublicPort(6379)}",
        KeyPrefix = prefix ?? $"t{IdFactory.System.NewGuid():N}:",
    };

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}

public sealed class RedisLeaseProviderFixture : LeaseProviderFixture
{
    private readonly ValkeyServer _server = new();
    private RedisConnection? _connection;

    public override ILeaseProvider Leases => new RedisLeaseProvider(_connection ?? throw new InvalidOperationException("The fixture has not started."), TimeProvider.System);

    public override async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _connection = new RedisConnection(_server.Options());
    }

    public override async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        await _server.DisposeAsync();
        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class RedisLeaseConformance(RedisLeaseProviderFixture fixture)
    : LeaseProviderConformanceTests<RedisLeaseProviderFixture>(fixture), IClassFixture<RedisLeaseProviderFixture>;

[Trait("Category", "Integration")]
public sealed class RedisCacheTests(ValkeyServer server) : IClassFixture<ValkeyServer>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task What_one_host_writes_or_removes__the_other_host_sees_at_once()
    {
        var options = server.Options();
        await using var first = new RedisConnection(options);
        await using var second = new RedisConnection(options);
        var one = new RedisDistributedCache(first, TimeProvider.System);
        var other = new RedisDistributedCache(second, TimeProvider.System);

        await one.SetAsync("vector", [1, 2, 3], new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10) }, Cancellation);
        var seen = await other.GetAsync("vector", Cancellation);
        await other.RemoveAsync("vector", Cancellation);
        var gone = await one.GetAsync("vector", Cancellation);

        seen.Should().Equal(1, 2, 3);
        gone.Should().BeNull("the cache has no level of its own in a host, so nothing is left stale after a removal");
    }

    [Fact]
    public async Task An_entry_with_an_absolute_expiry__is_gone_after_it()
    {
        await using var connection = new RedisConnection(server.Options());
        var cache = new RedisDistributedCache(connection, TimeProvider.System);

        Set(cache, "short", [7], new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMilliseconds(500) });
        var before = Get(cache, "short");
        await Task.Delay(TimeSpan.FromSeconds(1.2), Cancellation);

        before.Should().Equal(7);
        Get(cache, "short").Should().BeNull();
    }

    [Fact]
    public async Task A_sliding_entry__lives_while_it_is_read__but_never_past_its_absolute_end()
    {
        await using var connection = new RedisConnection(server.Options());
        var cache = new RedisDistributedCache(connection, TimeProvider.System);
        await cache.SetAsync("sliding", [1], new DistributedCacheEntryOptions { SlidingExpiration = TimeSpan.FromMilliseconds(800), AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(2) }, Cancellation);

        var alive = new List<bool>();
        for (var read = 0; read < 3; read++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), Cancellation);
            alive.Add(await cache.GetAsync("sliding", Cancellation) is not null);
        }

        await Task.Delay(TimeSpan.FromMilliseconds(600), Cancellation);
        await cache.RefreshAsync("sliding", Cancellation);
        await Task.Delay(TimeSpan.FromMilliseconds(700), Cancellation);

        alive.Should().OnlyContain(held => held, "each read within the window moved it");
        (await cache.GetAsync("sliding", Cancellation)).Should().BeNull("two seconds have passed, its absolute end");
    }

    [Fact]
    public async Task An_entry_without_expiry__stays__and_a_refresh_and_a_removal_of_a_missing_key_do_nothing()
    {
        await using var connection = new RedisConnection(server.Options());
        var cache = new RedisDistributedCache(connection, TimeProvider.System);

        Set(cache, "kept", [9], new DistributedCacheEntryOptions());
        Refresh(cache, "missing");
        Remove(cache, "missing");

        Get(cache, "kept").Should().Equal(9);
        Remove(cache, "kept");
        Get(cache, "kept").Should().BeNull();
    }

    [Fact]
    public async Task An_expiry_in_the_past__is_refused()
    {
        await using var connection = new RedisConnection(server.Options());
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero));
        var cache = new RedisDistributedCache(connection, clock);

        var act = () => cache.SetAsync("late", [1], new DistributedCacheEntryOptions { AbsoluteExpiration = clock.GetUtcNow().AddMinutes(-1) }, Cancellation);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Two_deployments_with_their_own_prefixes__do_not_see_each_others_entries_or_leases()
    {
        await using var first = new RedisConnection(server.Options("first:"));
        await using var second = new RedisConnection(server.Options("second:"));

        await new RedisDistributedCache(first, TimeProvider.System).SetAsync("shared-name", [1], new DistributedCacheEntryOptions(), Cancellation);
        await using var lease = await new RedisLeaseProvider(first, TimeProvider.System).TryAcquireAsync("scheduler", TimeSpan.FromMinutes(1), Cancellation);
        await using var other = await new RedisLeaseProvider(second, TimeProvider.System).TryAcquireAsync("scheduler", TimeSpan.FromMinutes(1), Cancellation);

        (await new RedisDistributedCache(second, TimeProvider.System).GetAsync("shared-name", Cancellation)).Should().BeNull();
        lease.Should().NotBeNull();
        other.Should().NotBeNull("a lease of one deployment says nothing about another");
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached__fails_as_a_transient_error__and_its_health_check_says_so()
    {
        await using var connection = new RedisConnection(new RedisOptions { Configuration = "127.0.0.1:9,connectTimeout=500,syncTimeout=500,asyncTimeout=500" });
        var cache = new RedisDistributedCache(connection, TimeProvider.System);

        var act = () => cache.GetAsync("any", Cancellation);
        var health = await new RedisHealthCheck(connection).CheckHealthAsync(new(), Cancellation);

        await act.Should().ThrowAsync<TransientPortException>();
        health.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task The_password__is_read_from_its_file__and_without_it_the_server_refuses()
    {
        const string Phrase = "valkey-" + "test-only";
        await using var guarded = new ContainerBuilder(ValkeyServer.Image)
            .WithCommand("valkey-server", "--requirepass", Phrase)
            .WithPortBinding(6379, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(6379))
            .Build();
        await guarded.StartAsync(Cancellation);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, Phrase + "\n", Cancellation);
            var address = $"{guarded.Hostname}:{guarded.GetMappedPublicPort(6379)},connectTimeout=2000,asyncTimeout=2000";
            await using var signedIn = new RedisConnection(new RedisOptions { Configuration = address, PasswordFile = file });
            await using var anonymous = new RedisConnection(new RedisOptions { Configuration = address });

            var known = new RedisDistributedCache(signedIn, TimeProvider.System);
            await known.SetAsync("guarded", [5], new DistributedCacheEntryOptions(), Cancellation);
            var refused = () => new RedisDistributedCache(anonymous, TimeProvider.System).GetAsync("guarded", Cancellation);

            (await known.GetAsync("guarded", Cancellation)).Should().Equal(5);
            await refused.Should().ThrowAsync<TransientPortException>();
        }
        finally
        {
            File.Delete(file);
        }
    }

    // The cache's synchronous members, called outside an asynchronous method as a synchronous caller would.
    private static void Set(IDistributedCache cache, string key, byte[] value, DistributedCacheEntryOptions options) => cache.Set(key, value, options);

    private static byte[]? Get(IDistributedCache cache, string key) => cache.Get(key);

    private static void Refresh(IDistributedCache cache, string key) => cache.Refresh(key);

    private static void Remove(IDistributedCache cache, string key) => cache.Remove(key);

    [Fact]
    public async Task The_health_check__reports_a_server_that_answers()
    {
        await using var connection = new RedisConnection(server.Options());

        var health = await new RedisHealthCheck(connection).CheckHealthAsync(new(), Cancellation);

        health.Status.Should().Be(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy);
    }
}
