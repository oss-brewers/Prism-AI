using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Plugins.Secrets.DataProtection.Tests;

/// <summary>One PostgreSQL container for the assembly, and a fresh database with the plugin's tables per caller.</summary>
internal static class SecretsServer
{
    private static readonly Lazy<Task<PostgresFixture>> _server = new(StartAsync);

    public static async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var server = await _server.Value.ConfigureAwait(false);
        var database = await server.CreateDatabaseAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var script in SecretsSchema.Schema.Scripts)
        {
            await ExecuteAsync(database, script.Sql, cancellationToken).ConfigureAwait(false);
        }

        return database;
    }

    public static async Task ExecuteAsync(string database, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<List<byte[]>> ReadAsync(string database, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var values = new List<byte[]>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            values.Add(reader.GetValue(0) is byte[] bytes ? bytes : System.Text.Encoding.UTF8.GetBytes(reader.GetString(0)));
        }

        return values;
    }

    /// <summary>A store on the database with a fresh 256-bit key-encryption key, or the one given.</summary>
    public static DataProtectionSecretStore Store(string database, string? key = null, string environment = "Development", ILogger<DataProtectionSecretStore>? logger = null, TimeProvider? timeProvider = null) =>
        new(
            new DataProtectionSecretsOptions { ConnectionString = database, KeyEncryption = KeyEncryption.Key, Key = key ?? NewKey() },
            new TestEnvironment(environment),
            timeProvider ?? TimeProvider.System,
            logger ?? NullLogger<DataProtectionSecretStore>.Instance);

    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static async Task<PostgresFixture> StartAsync()
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}

internal sealed class TestEnvironment(string name = "Development") : IHostEnvironment
{
    public string EnvironmentName { get; set; } = name;

    public string ApplicationName { get; set; } = "PrismRag.Plugins.Secrets.DataProtection.Tests";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>Captures everything logged, as a provider sees it: the message, every property and the exception's text.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _entries = new();

    public IReadOnlyList<string> Entries => [.. _entries];

    public string All => string.Join(Environment.NewLine, _entries);

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturingLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var properties = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(" ", pairs.Select(pair => $"{pair.Key}={pair.Value}")) : string.Empty;
            provider._entries.Enqueue($"{logLevel} {category}: {formatter(state, exception)} | {properties} | {exception}");
        }
    }
}
