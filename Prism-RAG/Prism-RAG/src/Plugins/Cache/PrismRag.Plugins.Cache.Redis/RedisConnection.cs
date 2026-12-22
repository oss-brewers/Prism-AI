using PrismRag.Abstractions.Errors;
using StackExchange.Redis;

namespace PrismRag.Plugins.Cache.Redis;

/// <summary>
/// The one connection the cache and the leases share. It is made when it is first needed and reconnects by itself;
/// an operation that fails because the server cannot be reached fails as a transient port error.
/// </summary>
internal sealed class RedisConnection(RedisOptions options) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ConnectionMultiplexer? _multiplexer;

    /// <summary>What the keys begin with.</summary>
    public string Prefix { get; } = options.KeyPrefix;

    /// <summary>The database, connecting first when there is no connection yet.</summary>
    public async Task<IDatabase> DatabaseAsync(CancellationToken cancellationToken)
    {
        if (_multiplexer is { } ready)
        {
            return ready.GetDatabase();
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _multiplexer ??= await ConnectAsync().ConfigureAwait(false);
            return _multiplexer.GetDatabase();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The database, for the synchronous members of the cache.</summary>
    public IDatabase Database() => DatabaseAsync(CancellationToken.None).GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (_multiplexer is { } multiplexer)
        {
            await multiplexer.DisposeAsync().ConfigureAwait(false);
        }

        _gate.Dispose();
    }

    /// <summary>Runs an operation, and turns a failure of the server into the port's error.</summary>
    public static async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, string what, CancellationToken cancellationToken)
    {
        try
        {
            return await call(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            throw new TransientPortException($"Redis could not {what}: {exception.Message}", exception);
        }
    }

    private async Task<ConnectionMultiplexer> ConnectAsync()
    {
        var configuration = ConfigurationOptions.Parse(options.Configuration);
        if (options.PasswordFile is { Length: > 0 } file)
        {
            configuration.Password = (await File.ReadAllTextAsync(file).ConfigureAwait(false)).Trim();
        }

        // The connection is made in the background and retried, so a host starts while the server is still coming up.
        configuration.AbortOnConnectFail = false;
        return await CallAsync(_ => ConnectionMultiplexer.ConnectAsync(configuration), "be reached", CancellationToken.None).ConfigureAwait(false);
    }
}
