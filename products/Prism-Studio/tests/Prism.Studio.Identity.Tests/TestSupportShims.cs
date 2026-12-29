using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Identity.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>What the received tests composed from Prism-RAG's infrastructure, over Studio's: the database the test's connection string names
/// (Studio's migrated schema, as the application's role), and Data Protection with its keys in a folder of that database's own, so that two
/// hosts of one test share them as two replicas do. Named as Prism-RAG's were, so that the received tests change as little as they can.</summary>
internal static class TestSupportShims
{
    /// <summary>The workspace scope needs no registration in Studio.</summary>
    public static IServiceCollection AddPrismRagTenancy(this IServiceCollection services) => services;

    /// <summary>The data source of <c>ConnectionStrings:prismrag</c> and the host's Data Protection.</summary>
    public static IServiceCollection AddPrismRagPersistence(this IServiceCollection services, IConfiguration configuration, bool checkSchemaVersion = true)
    {
        var connection = configuration.GetConnectionString("prismrag") ?? throw new InvalidOperationException("The tests name the database as ConnectionStrings:prismrag.");
        services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
        var database = new NpgsqlConnectionStringBuilder(connection).Database ?? "default";
        services.AddDataProtection().SetApplicationName("prism-studio")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(Path.GetTempPath(), "prism-studio-identity-tests", database)));
        return services;
    }
}

/// <summary>An authenticator's secrets in memory, for tests that look at them.</summary>
internal sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _secrets = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public IReadOnlyCollection<string> References
    {
        get
        {
            lock (_gate)
            {
                return [.. _secrets.Keys];
            }
        }
    }

    public Task<SecretRef> StoreAsync(SecretScope scope, string name, string value, CancellationToken cancellationToken)
    {
        var reference = $"mem:{scope.ToString().ToLowerInvariant()}:{name}:{Guid.NewGuid():N}";
        lock (_gate)
        {
            _secrets[reference] = value;
        }

        return Task.FromResult(new SecretRef(reference));
    }

    public Task<string> RevealAsync(SecretRef reference, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return _secrets.TryGetValue(reference.Value, out var value) ? Task.FromResult(value) : throw new KeyNotFoundException("The secret is not in the store.");
        }
    }

    public Task DeleteAsync(SecretRef reference, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _secrets.Remove(reference.Value);
        }

        return Task.CompletedTask;
    }
}
