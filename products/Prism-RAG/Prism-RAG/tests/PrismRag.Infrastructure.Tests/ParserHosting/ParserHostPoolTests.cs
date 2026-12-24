using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Infrastructure.ParserHosting;

namespace PrismRag.Infrastructure.Tests.ParserHosting;

[Trait("Category", "Component")]
public sealed class ParserHostPoolTests
{
    private static ParserHostPool Pool(FakeChildFactory factory, int size = 2, int recycleAfter = 50) =>
        new(factory, new ParserHostOptions { PoolSize = size, RecycleAfterDocuments = recycleAfter }, NullLogger<ParserHostPool>.Instance);

    [Fact]
    public async Task A_lease__gives_a_healthy_process__and_a_returned_one_is_kept_for_the_next()
    {
        var factory = new FakeChildFactory();
        await using var pool = Pool(factory);

        IParserHostChild first;
        await using (var lease = await pool.LeaseAsync(TestContext.Current.CancellationToken))
        {
            lease.Child.IsHealthy.Should().BeTrue();
            first = lease.Child;
        }

        await using (var again = await pool.LeaseAsync(TestContext.Current.CancellationToken))
        {
            again.Child.Should().BeSameAs(first);
        }

        factory.Started.Should().ContainSingle();
        pool.Health.Should().Be(new ParserHostPoolHealth(2, 1, 1, null));
    }

    [Fact]
    public async Task A_process_that_failed__is_stopped_and_replaced()
    {
        var factory = new FakeChildFactory();
        await using var pool = Pool(factory);

        var lease = await pool.LeaseAsync(TestContext.Current.CancellationToken);
        var failed = (FakeChild)lease.Child;
        lease.MarkFaulted();
        await lease.DisposeAsync();
        await lease.DisposeAsync();

        await using var next = await pool.LeaseAsync(TestContext.Current.CancellationToken);

        failed.Disposed.Should().BeTrue();
        next.Child.Should().NotBeSameAs(failed);
        factory.Started.Should().HaveCount(2);
    }

    [Fact]
    public async Task An_idle_process_that_has_ended__is_replaced_at_the_next_lease()
    {
        var factory = new FakeChildFactory();
        await using var pool = Pool(factory);
        await (await pool.LeaseAsync(TestContext.Current.CancellationToken)).DisposeAsync();
        var ended = factory.Started.Single();
        ended.Healthy = false;

        await using var next = await pool.LeaseAsync(TestContext.Current.CancellationToken);

        next.Child.Should().NotBeSameAs(ended);
        ended.Disposed.Should().BeTrue();
        pool.Health.Running.Should().Be(1);
    }

    [Fact]
    public async Task A_process__is_recycled_after_the_operations_it_may_run()
    {
        var factory = new FakeChildFactory();
        await using var pool = Pool(factory, recycleAfter: 3);

        for (var operation = 0; operation < 4; operation++)
        {
            await using var lease = await pool.LeaseAsync(TestContext.Current.CancellationToken);
            await lease.Child.SendAsync(new ParseMessage { ParserId = "p", Workspace = "w", Document = "d", File = new ParserHostFile("a", "a", 1), SourcePath = "s", OutputDirectory = "o" }, null, TestContext.Current.CancellationToken);
        }

        factory.Started.Should().HaveCount(2, "the first process ran three operations and was replaced");
        factory.Started.First().Disposed.Should().BeTrue();
        factory.Started.Last().RequestsServed.Should().Be(1);
    }

    [Fact]
    public async Task The_pool_size__is_respected_under_concurrency()
    {
        var factory = new FakeChildFactory();
        await using var pool = Pool(factory, size: 2);
        var current = 0;
        var most = 0;

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await using var lease = await pool.LeaseAsync(TestContext.Current.CancellationToken);
            var now = Interlocked.Increment(ref current);
            InterlockedMax(ref most, now);
            await Task.Delay(30, TestContext.Current.CancellationToken);
            Interlocked.Decrement(ref current);
        }, TestContext.Current.CancellationToken)));

        most.Should().Be(2);
        factory.Started.Should().HaveCount(2);
    }

    [Fact]
    public async Task Shutting_down__stops_every_process__idle_or_returned_later()
    {
        var factory = new FakeChildFactory();
        var pool = Pool(factory);
        var held = await pool.LeaseAsync(TestContext.Current.CancellationToken);
        await (await pool.LeaseAsync(TestContext.Current.CancellationToken)).DisposeAsync();

        await pool.DisposeAsync();
        await pool.DisposeAsync();
        await held.DisposeAsync();

        factory.Started.Should().HaveCount(2).And.OnlyContain(child => child.Disposed);
        var lease = async () => await pool.LeaseAsync(TestContext.Current.CancellationToken);
        await lease.Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task A_start_that_fails__is_reported_by_the_health__and_frees_its_slot()
    {
        var factory = new FakeChildFactory { Failure = "The parser host is not installed." };
        await using var pool = Pool(factory, size: 1);
        var check = new ParserHostHealthCheck(pool);
        var context = new HealthCheckContext { Registration = new HealthCheckRegistration(ParserHostHealthCheck.Name, check, HealthStatus.Degraded, []) };

        var lease = async () => await pool.LeaseAsync(TestContext.Current.CancellationToken);

        await lease.Should().ThrowAsync<ParserHostFaultException>();
        pool.Health.LastStartFailure.Should().Be("The parser host is not installed.");
        (await check.CheckHealthAsync(context, TestContext.Current.CancellationToken)).Status.Should().Be(HealthStatus.Degraded);

        factory.Failure = null;
        await using (await pool.LeaseAsync(TestContext.Current.CancellationToken))
        {
            pool.Health.LastStartFailure.Should().BeNull("a start succeeded since");
        }

        var healthy = await check.CheckHealthAsync(context, TestContext.Current.CancellationToken);
        healthy.Status.Should().Be(HealthStatus.Healthy);
        healthy.Description.Should().Be("1 of at most 1 parser host processes are running.");
    }

    [Fact]
    public void A_pool_without_a_slot__cannot_be_made()
    {
        var make = () => Pool(new FakeChildFactory(), size: 0);

        make.Should().Throw<ArgumentOutOfRangeException>();
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }
}
