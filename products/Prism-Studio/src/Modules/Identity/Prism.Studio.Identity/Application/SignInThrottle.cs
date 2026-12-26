using System.Collections.Concurrent;
using Prism.Studio.Identity.Domain;

namespace Prism.Studio.Identity.Application;

/// <summary>The guessing limit of an address (L08, section 1.1): failures from one address are counted in a window of <see cref="Window"/>; from
/// the <see cref="IdentityModuleOptions.MaximumFailedSignInsFromAddress"/>th, each delays that address's next attempt, by a minute and then twice
/// as long each time, up to the lockout. An account's own limit is kept on its row (<see cref="User.RecordFailedSignIn"/>). This one is kept in the
/// instance's memory: a deployment of several instances limits each address on each instance (STATUS, open items).</summary>
internal sealed class SignInThrottle(IdentityModuleOptions options, TimeProvider time)
{
    /// <summary>The window failures are counted in.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, State> _addresses = new(StringComparer.Ordinal);

    private sealed record State(int Failures, DateTimeOffset Since, DateTimeOffset? Until);

    /// <summary>How long the address must wait before it may try again; null when it may now.</summary>
    public TimeSpan? WaitOf(string? address)
    {
        if (address is null || !_addresses.TryGetValue(address, out var state) || state.Until is not { } until)
        {
            return null;
        }

        var left = until - time.GetUtcNow();
        return left > TimeSpan.Zero ? left : null;
    }

    /// <summary>Records a failure from the address.</summary>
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
