using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Migrator.Tests;

/// <summary><c>--wait</c> (WP-9.7): a host's init container waits for the schema the migration job records.</summary>
[Trait("Category", "Unit")]
public sealed class SchemaWaitTests
{
    private static readonly TimeSpan _interval = TimeSpan.FromMilliseconds(5);

    [Fact]
    public async Task The_wait__ends_once_the_schema_is_recorded__through_an_unreachable_database_and_an_older_schema()
    {
        var reader = new ScriptedReader(new NpgsqlException("connection refused"), null, new SchemaVersion(RelationalSchema.Current.Major, RelationalSchema.Current.Minor - 1), RelationalSchema.Current);

        var outcome = await SchemaWait.WaitAsync(Guard(reader), TimeSpan.FromMinutes(1), _interval, TimeProvider.System, TestContext.Current.CancellationToken);

        outcome.Should().BeNull();
        reader.Reads.Should().Be(4);
    }

    [Fact]
    public async Task A_schema_never_recorded__ends_the_wait_with_the_reason_after_the_timeout()
    {
        var reader = new ScriptedReader((object?)null);

        var outcome = await SchemaWait.WaitAsync(Guard(reader), TimeSpan.FromMilliseconds(60), _interval, TimeProvider.System, TestContext.Current.CancellationToken);

        outcome.Should().Contain("no schema version");
        reader.Reads.Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task A_newer_major_schema__is_not_one_to_run_against()
    {
        var reader = new ScriptedReader(new SchemaVersion(RelationalSchema.Current.Major + 1, 0));

        var outcome = await SchemaWait.WaitAsync(Guard(reader), TimeSpan.FromMilliseconds(20), _interval, TimeProvider.System, TestContext.Current.CancellationToken);

        outcome.Should().Contain("newer release");
    }

    private static SchemaVersionGuard Guard(ISchemaInfoReader reader) => new(reader, NullLogger<SchemaVersionGuard>.Instance);

    // Answers each read with the next of its answers, the last one again once they run out; an exception is thrown.
    private sealed class ScriptedReader(params object?[] answers) : ISchemaInfoReader
    {
        public int Reads { get; private set; }

        public Task<SchemaVersion?> ReadAsync(string component, CancellationToken cancellationToken)
        {
            var answer = answers[Math.Min(Reads++, answers.Length - 1)];
            return answer is Exception exception ? Task.FromException<SchemaVersion?>(exception) : Task.FromResult((SchemaVersion?)answer);
        }
    }
}
