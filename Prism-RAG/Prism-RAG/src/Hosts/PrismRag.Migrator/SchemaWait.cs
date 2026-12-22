using Npgsql;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Migrator;

/// <summary>
/// <c>--wait</c> (WP-9.7, FR-ADM-011): waits until the database is at a schema this release runs against, as the hosts'
/// own <see cref="SchemaVersionGuard"/> judges it, while a migrator run elsewhere (a Kubernetes job) applies it. A host's
/// init container runs it, so that the host starts once the migration is done instead of failing until it is.
/// </summary>
internal static class SchemaWait
{
    /// <summary>How long to wait between two looks.</summary>
    public static TimeSpan Interval { get; } = TimeSpan.FromSeconds(2);

    /// <summary>Null once the schema is one the hosts run against; otherwise why not, after <paramref name="timeout"/>.</summary>
    public static async Task<string?> WaitAsync(SchemaVersionGuard guard, TimeSpan timeout, TimeSpan interval, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(timeProvider);
        var deadline = timeProvider.GetUtcNow() + timeout;
        while (true)
        {
            string reason;
            try
            {
                await guard.CheckAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }
            catch (SchemaVersionMismatchException mismatch)
            {
                reason = mismatch.Message;
            }
            catch (NpgsqlException unreachable)
            {
                reason = $"The database cannot be reached yet: {unreachable.Message}";
            }

            if (timeProvider.GetUtcNow() + interval > deadline)
            {
                return reason;
            }

            await Task.Delay(interval, timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }
}
