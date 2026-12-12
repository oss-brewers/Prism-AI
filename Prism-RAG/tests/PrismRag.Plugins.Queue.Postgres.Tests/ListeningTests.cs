using Npgsql;

namespace PrismRag.Plugins.Queue.Postgres.Tests;

/// <summary>D-R1-56: every waiter of a channel shares one listening connection of the process.</summary>
[Trait("Category", "Integration")]
public sealed class ListeningTests : IAsyncLifetime
{
    private QueueDatabase _database = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _database = await QueueServer.CreateAsync(Cancellation, options => options.PollInterval = TimeSpan.FromMilliseconds(200));

    public async ValueTask DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Twenty_waiters_on_a_channel__hold_one_connection__and_each_is_woken_by_its_own_payload()
    {
        var waiters = new List<Listening>();
        for (var number = 0; number < 20; number++)
        {
            waiters.Add(await Listening.StartAsync(_database, QueueDatabase.BusChannel, Cancellation));
        }

        (await ListeningConnectionsAsync()).Should().Be(1);
        await NotifyAsync("subscription-7");

        (await waiters[7].WaitAsync("subscription-7", TimeSpan.FromSeconds(10), Cancellation)).Should().BeTrue();
        (await waiters[8].WaitAsync("subscription-8", TimeSpan.FromMilliseconds(300), Cancellation)).Should().BeFalse("no notification named it");
        (await waiters[8].WaitAsync("subscription-7", TimeSpan.Zero, Cancellation)).Should().BeTrue("every waiter hears every notification of the channel");

        foreach (var waiter in waiters)
        {
            await waiter.DisposeAsync();
        }

        _database.Listener(QueueDatabase.BusChannel).Waiters.Should().Be(0);
    }

    [Fact]
    public async Task The_listening_connection_ended_by_the_server__is_opened_again__and_its_waiters_are_woken_after()
    {
        await using var waiter = await Listening.StartAsync(_database, QueueDatabase.JobsChannel, Cancellation);
        (await TerminateListeningAsync()).Should().Be(1);

        // A notification sent while the connection is away is not heard; the waiter's interval covers it. Once listened to again,
        // the next one is.
        var heard = false;
        for (var attempt = 0; attempt < 50 && !heard; attempt++)
        {
            await NotifyAsync("documents");
            heard = await waiter.WaitAsync("documents", TimeSpan.FromMilliseconds(200), Cancellation);
        }

        heard.Should().BeTrue();
        (await ListeningConnectionsAsync()).Should().Be(1);
    }

    [Fact]
    public async Task A_database_that_cannot_be_reached__fails_the_start_of_a_waiter__with_the_reason()
    {
        await using var missing = new QueueDatabase(new QueuePostgresOptions { ConnectionString = "Host=127.0.0.1;Port=1;Database=none;Timeout=1", PollInterval = TimeSpan.FromMilliseconds(100) });

        var start = () => Listening.StartAsync(missing, QueueDatabase.BusChannel, Cancellation);

        await start.Should().ThrowAsync<NpgsqlException>();
        missing.Listener(QueueDatabase.BusChannel).Waiters.Should().Be(0);
    }

    [Fact]
    public async Task A_database_disposed_without_waiting__stops_its_listeners__and_takes_no_new_waiter()
    {
        var database = await QueueServer.CreateAsync(Cancellation);
        await using (await Listening.StartAsync(database, QueueDatabase.BusChannel, Cancellation))
        {
            DisposeAtOnce(database);
        }

        var start = () => Listening.StartAsync(database, QueueDatabase.BusChannel, Cancellation);

        await start.Should().ThrowAsync<ObjectDisposedException>();

        // A container that disposes synchronously does not wait for the listeners' loops.
        static void DisposeAtOnce(IDisposable disposable) => disposable.Dispose();
    }

    private async Task<long> ListeningConnectionsAsync() =>
        await QueueServer.CountAsync(_database, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND query LIKE 'LISTEN %'");

    private async Task<long> TerminateListeningAsync() =>
        await QueueServer.CountAsync(_database, "SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND query LIKE 'LISTEN %'");

    private async Task NotifyAsync(string payload)
    {
        await using var connection = await _database.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand("SELECT pg_notify(@channel, @payload)", connection);
        command.Parameters.AddWithValue("channel", payload == "documents" ? QueueDatabase.JobsChannel : QueueDatabase.BusChannel);
        command.Parameters.AddWithValue("payload", payload);
        await command.ExecuteScalarAsync(Cancellation);
    }
}
