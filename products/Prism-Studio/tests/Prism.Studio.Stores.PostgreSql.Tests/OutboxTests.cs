using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Infrastructure.Messaging;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Stores.PostgreSql.Tests;

/// <summary>T0.6: a message is written if and only if its transaction commits; it is delivered, retried on failure, and processed once.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class OutboxTests(PostgreSqlFixture postgres)
{
    private static readonly JsonElement Payload = JsonElement.Parse("""{"design":"intake"}""");

    private sealed class Handler(Func<OutboxMessage, ValueTask>? act = null) : IIntegrationEventHandler
    {
        public List<OutboxMessage> Seen { get; } = [];

        public IReadOnlyCollection<string> Types { get; } = ["studio.design.published"];

        public async ValueTask HandleAsync(OutboxMessage message, CancellationToken ct)
        {
            Seen.Add(message);
            if (act is not null)
            {
                await act(message);
            }
        }
    }

    private static async Task<int> PendingAsync(StoreDatabase db)
    {
        await using var connection = new Npgsql.NpgsqlConnection(db.Owner);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("SELECT count(*) FROM prism_studio.outbox_messages WHERE delivered_at IS NULL", connection);
        return Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task A_message_exists_only_if_its_transaction_commits()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var writer = new OutboxWriter(TimeProvider.System);
        var ct = TestContext.Current.CancellationToken;
        using var scope = WorkspaceScope.Begin(new WorkspaceId("acme"));
        await using (var rolledBack = await db.Source.BeginAsync(ct))
        {
            await writer.WriteAsync(rolledBack, "studio.design.published", Payload, null, ct);
        }

        (await PendingAsync(db)).Should().Be(0);
        await using (var committed = await db.Source.BeginAsync(ct))
        {
            await writer.WriteAsync(committed, "studio.design.published", Payload, null, ct);
            await committed.CommitAsync(ct);
        }

        (await PendingAsync(db)).Should().Be(1);
    }

    [Fact]
    public async Task The_dispatcher_delivers_each_message_and_retries_a_failure()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 25, 9, 0, 0, TimeSpan.Zero));
        var ct = TestContext.Current.CancellationToken;
        using (WorkspaceScope.Begin(new WorkspaceId("acme")))
        {
            await using var tx = await db.Source.BeginAsync(ct);
            await new OutboxWriter(time).WriteAsync(tx, "studio.design.published", Payload, null, ct);
            await tx.CommitAsync(ct);
        }

        var fails = true;
        var handler = new Handler(_ => fails ? throw new InvalidOperationException("down") : ValueTask.CompletedTask);
        var dispatcher = new OutboxDispatcher(db.Source, new PostgreSqlLeaseStore(db.Source, time), [handler], time, NullLogger<OutboxDispatcher>.Instance);
        (await dispatcher.DispatchOnceAsync(ct)).Should().Be(0);
        (await PendingAsync(db)).Should().Be(1);

        fails = false;
        (await dispatcher.DispatchOnceAsync(ct)).Should().Be(0, "a failed message waits for its backoff");
        time.Advance(TimeSpan.FromSeconds(3));
        (await dispatcher.DispatchOnceAsync(ct)).Should().Be(1);
        (await PendingAsync(db)).Should().Be(0);
        handler.Seen.Should().HaveCount(2).And.OnlyContain(m => m.Workspace == "acme");
    }

    [Fact]
    public async Task The_inbox_processes_a_message_once()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var inbox = new PostgreSqlInbox(db.Source, TimeProvider.System);
        var id = Guid.CreateVersion7();
        var count = 0;
        using var scope = WorkspaceScope.Begin(new WorkspaceId("acme"));
        (await inbox.ProcessOnceAsync("projector", id, _ => { count++; return ValueTask.CompletedTask; }, TestContext.Current.CancellationToken)).Should().BeTrue();
        (await inbox.ProcessOnceAsync("projector", id, _ => { count++; return ValueTask.CompletedTask; }, TestContext.Current.CancellationToken)).Should().BeFalse();
        (await inbox.ProcessOnceAsync("auditor", id, _ => { count++; return ValueTask.CompletedTask; }, TestContext.Current.CancellationToken)).Should().BeTrue();
        count.Should().Be(2);
    }

    [Fact]
    public async Task Work_that_fails_leaves_the_message_unprocessed()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var inbox = new PostgreSqlInbox(db.Source, TimeProvider.System);
        var id = Guid.CreateVersion7();
        using var scope = WorkspaceScope.Begin(new WorkspaceId("acme"));
        await FluentActions.Awaiting(() => inbox.ProcessOnceAsync("projector", id, _ => throw new InvalidOperationException(), TestContext.Current.CancellationToken).AsTask())
            .Should().ThrowAsync<InvalidOperationException>();
        (await inbox.ProcessOnceAsync("projector", id, _ => ValueTask.CompletedTask, TestContext.Current.CancellationToken)).Should().BeTrue();
    }
}
