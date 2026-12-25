using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Studio.Infrastructure.Limits;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Stores.PostgreSql.Tests;

/// <summary>T4.8: a limit holds across two instances, and the bucket asks the table about once a second for a busy key (L08, section 6).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RateLimiterTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_limit_holds_across_two_instances()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(app);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 25, 10, 0, 5, TimeSpan.Zero));
        var one = new PostgreSqlRateLimiter(new StudioDataSource(data), time);
        var two = new PostgreSqlRateLimiter(new StudioDataSource(data), time);
        var limit = new RateLimit("app", 50, TimeSpan.FromMinutes(1));

        var admitted = 0;
        for (var i = 0; i < 40; i++)
        {
            admitted += (await one.TryAcquireAsync(limit, "app-1", Ct)).Admitted ? 1 : 0;
            admitted += (await two.TryAcquireAsync(limit, "app-1", Ct)).Admitted ? 1 : 0;
        }

        admitted.Should().Be(50, "the two instances share the window's count");
        var refused = await one.TryAcquireAsync(limit, "app-1", Ct);
        refused.Admitted.Should().BeFalse();
        refused.RetryAfterSeconds.Should().Be(55, "the window ends at the minute");
        refused.ToError("of the app").Details["retryAfter"].Should().Be("55");
        (await one.TryAcquireAsync(limit, "app-2", Ct)).Admitted.Should().BeTrue("another key has its own count");

        time.Advance(TimeSpan.FromMinutes(1));
        (await two.TryAcquireAsync(limit, "app-1", Ct)).Admitted.Should().BeTrue("a new window");
    }

    [Fact]
    public async Task The_bucket_asks_the_table_about_once_a_second_for_a_busy_key()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(app);
        var limiter = new PostgreSqlRateLimiter(new StudioDataSource(data), new FakeTimeProvider(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero)));

        for (var i = 0; i < 100; i++)
        {
            (await limiter.TryAcquireAsync(RateLimit.App, "busy", Ct)).Admitted.Should().BeTrue();
        }

        limiter.Queries.Should().Be(10, "600 a minute is 10 a second, taken from the table 10 at a time");
        (await limiter.PurgeAsync(new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero), Ct)).Should().Be(1);
        (await limiter.PurgeAsync(new DateTimeOffset(2026, 12, 25, 11, 0, 0, TimeSpan.Zero), Ct)).Should().Be(0);
    }
}

/// <summary>T4.8: the audit outbox of a design part that runs apart: delivered once, in order, marked only after the writer returns.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AuditOutboxTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AuditEntry Entry(string action) => new("user", "user:ada", action, "workspace", "acme", "success", DateTimeOffset.UtcNow);

    [Fact]
    public async Task Records_are_delivered_once_in_order_and_marked_only_after_the_writer_returns()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(app);
        var source = new StudioDataSource(data);
        var auditor = new OutboxAuditor(source, TimeProvider.System);
        var agents = new FakeAgentPlane();
        var delivery = new AuditDelivery(source, agents, TimeProvider.System, NullLogger<AuditDelivery>.Instance);
        foreach (var action in new[] { "studio.policy.changed", "studio.key.created", "studio.secret.set" })
        {
            await auditor.RecordAsync(new WorkspaceId("acme"), Entry(action), Ct);
        }

        await auditor.RecordAsync(null, Entry("studio.workspace.deleted"), Ct);

        agents.Failure = new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, "down"));
        (await delivery.RunOnceAsync(100, Ct)).Should().Be(0);
        (await CountAsync(owner, "delivered_at IS NULL")).Should().Be(4, "nothing is marked while the writer fails");

        agents.Failure = null;
        (await delivery.RunOnceAsync(100, Ct)).Should().Be(4);
        (await delivery.RunOnceAsync(100, Ct)).Should().Be(0, "a record is delivered once");

        var reader = new Principal(new WorkspaceId("acme"), "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]);
        var chain = await agents.QueryAuditAsync(reader, new AuditQuery(), Ct);
        chain.Records.Select(r => r.Entry.Action).Should().Equal("studio.policy.changed", "studio.key.created", "studio.secret.set");
        (await agents.QueryAuditAsync(reader, new AuditQuery { System = true }, Ct)).Records.Should().ContainSingle(r => r.Entry.Action == "studio.workspace.deleted");
    }

    private static async Task<long> CountAsync(string owner, string where)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var count = new NpgsqlCommand($"SELECT count(*) FROM prism_studio.audit_outbox WHERE {where}", connection);
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }
}
