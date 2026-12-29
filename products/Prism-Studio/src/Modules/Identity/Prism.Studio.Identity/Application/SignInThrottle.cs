using System.Collections.Concurrent;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Identity.Application;

/// <summary>The guessing limit of an address (L08, section 1.1): failures from one address are counted in a window of <see cref="Window"/>; from
/// the <see cref="IdentityModuleOptions.MaximumFailedSignInsFromAddress"/>th, each delays that address's next attempt, by a minute and then twice
/// as long each time, up to the lockout. An account's own limit is kept on its row (<see cref="User.RecordFailedSignIn"/>). Where the host has
/// Studio's store this one is kept in <c>rate_counters</c>, so that every instance of a deployment limits an address alike: a row
/// <c>sign-in:&lt;address&gt;</c> counts the failures of a fixed window, and a row <c>sign-in-wait:&lt;address&gt;</c> holds, as its time, the moment the
/// address may try again. Without the store it is kept in the instance's memory.</summary>
internal sealed class SignInThrottle(IdentityModuleOptions options, TimeProvider time, StudioDataSource? source = null)
{
    /// <summary>The window failures are counted in.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, State> _addresses = new(StringComparer.Ordinal);

    private sealed record State(int Failures, DateTimeOffset Since, DateTimeOffset? Until);

    /// <summary>How long the address must wait before it may try again, across the deployment where the host has Studio's store; null when it may
    /// now.</summary>
    public async ValueTask<TimeSpan?> WaitOfAsync(string? address, CancellationToken ct)
    {
        if (source is null || address is null)
        {
            return WaitOf(address);
        }

        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("SELECT max(window_start) FROM prism_studio.rate_counters WHERE key = @key");
        read.Parameters.AddWithValue("key", WaitKey(address));
        DateTimeOffset? until = null;
        await using (var reader = await read.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct) && !reader.IsDBNull(0))
            {
                until = reader.GetFieldValue<DateTimeOffset>(0);
            }
        }

        await tx.CommitAsync(ct);
        var left = until - time.GetUtcNow();
        return left > TimeSpan.Zero ? left : null;
    }

    /// <summary>Records a failure from the address, across the deployment where the host has Studio's store.</summary>
    public async ValueTask FailedAsync(string? address, CancellationToken ct)
    {
        if (source is null || address is null)
        {
            Failed(address);
            return;
        }

        var now = time.GetUtcNow();
        var window = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % Window.Ticks), TimeSpan.Zero);
        await using var tx = await source.BeginAsync(ct);
        int failures;
        await using (var count = tx.Command("""
            INSERT INTO prism_studio.rate_counters (key, window_start, count) VALUES (@key, @window, 1)
            ON CONFLICT (key, window_start) DO UPDATE SET count = rate_counters.count + 1
            RETURNING count
            """))
        {
            count.Parameters.AddWithValue("key", CountKey(address));
            count.Parameters.AddWithValue("window", window);
            failures = (int)(await count.ExecuteScalarAsync(ct))!;
        }

        var limit = options.MaximumFailedSignInsFromAddress;
        if (failures >= limit)
        {
            await using var wait = tx.Command("""
                DELETE FROM prism_studio.rate_counters WHERE key = @key;
                INSERT INTO prism_studio.rate_counters (key, window_start, count) VALUES (@key, @until, 0)
                """);
            wait.Parameters.AddWithValue("key", WaitKey(address));
            wait.Parameters.AddWithValue("until", now + User.SignInDelay(failures - limit, options.LockoutDuration));
            await wait.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    private static string CountKey(string address) => "sign-in:" + address;

    private static string WaitKey(string address) => "sign-in-wait:" + address;

    /// <summary>How long the address must wait before it may try again on this instance; null when it may now.</summary>
    public TimeSpan? WaitOf(string? address)
    {
        if (address is null || !_addresses.TryGetValue(address, out var state) || state.Until is not { } until)
        {
            return null;
        }

        var left = until - time.GetUtcNow();
        return left > TimeSpan.Zero ? left : null;
    }

    /// <summary>Records a failure from the address on this instance.</summary>
    public void Failed(string? address)
    {
        if (address is null)
        {
            return;
        }

        var now = time.GetUtcNow();
        _addresses.AddOrUpdate(address, _ => Next(new State(0, now, null), now), (_, state) => Next(now - state.Since > Window ? new State(0, now, null) : state, now));

        // Addresses whose window has passed are forgotten, so that the map does not grow without end.
        if (_addresses.Count > 10_000)
        {
            foreach (var (key, state) in _addresses)
            {
                if (now - state.Since > Window && (state.Until is null || state.Until < now))
                {
                    _addresses.TryRemove(key, out _);
                }
            }
        }
    }

    private State Next(State state, DateTimeOffset now)
    {
        var failures = state.Failures + 1;
        var limit = options.MaximumFailedSignInsFromAddress;
        return state with { Failures = failures, Until = failures >= limit ? now + User.SignInDelay(failures - limit, options.LockoutDuration) : state.Until };
    }
}
