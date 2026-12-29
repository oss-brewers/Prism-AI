using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Planes.Context;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Credentials;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>The real context plane over HTTP, with one binding of acme, <c>main</c>, at an address and with a shared key: Studio's own service tokens
/// (HS256 by the binding's key), its transport, retries and circuit. The bindings and the credential are in memory, so no database is needed; the
/// key ring is never asked, since a shared key signs every token.</summary>
internal sealed class PlaneRig : IAsyncDisposable
{
    private PlaneRig(ServiceProvider services, string key)
    {
        Services = services;
        Key = key;
    }

    public ServiceProvider Services { get; }

    /// <summary>The binding's shared key, base64.</summary>
    public string Key { get; }

    public IContextPlane Plane => Services.GetRequiredService<IContextPlane>();

    public ContextTransport Transport => Services.GetRequiredService<ContextTransport>();

    public IServiceTokenSource Tokens => Services.GetRequiredService<IServiceTokenSource>();

    /// <summary>Ana, a builder of acme, who authors the corpus.</summary>
    public static Principal Ana => new Principal(KnowledgeRig.Acme, "user:ana", PrincipalKind.User).WithPermissions(PermissionMap.For(WorkspaceRole.Builder));

    /// <summary>A plane whose binding <c>main</c> is at the address given, with the key given.</summary>
    public static PlaneRig Create(Uri endpoint, string? key = null, Microsoft.Extensions.Logging.ILoggerProvider? logs = null)
    {
        key ??= Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Studio:Planes:Context:AllowedEndpoints:0"] = endpoint.ToString(),
            ["Prism:Studio:Planes:Context:RetryDelay"] = "00:00:00.010",
            ["Prism:Studio:Planes:Context:ReadTimeout"] = "00:00:20",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging(b =>
        {
            if (logs is not null)
            {
                b.AddProvider(logs);
            }
        });
        services.AddSingleton(new StudioDataSource(NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused")));
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<SigningKeyRing>();
        services.AddSingleton(new ServiceTokenOptions { Issuer = PrismRagHost.Issuer });
        services.AddSingleton<IServiceTokenSource, ServiceTokenSource>();
        services.AddSingleton<IWorkspaceSecretReader>(new Secrets(key));
        services.AddSingleton<IContextBindingSource>(new Bindings(new ContextBinding("main", "Prism-RAG", ContextBindingMode.Http) { Endpoint = endpoint, CredentialSecret = "prism-rag-key" }));
        services.AddPrismStudioContextPlane(configuration);
        return new PlaneRig(services.BuildServiceProvider(), key);
    }

    public ValueTask DisposeAsync() => Services.DisposeAsync();

    private sealed class Secrets(string key) : IWorkspaceSecretReader
    {
        public ValueTask<string> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct) => ValueTask.FromResult(key);
    }

    private sealed class Bindings(params ContextBinding[] bindings) : IContextBindingSource
    {
        public ValueTask<IReadOnlyList<ContextBinding>> ListAsync(WorkspaceId workspace, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<ContextBinding>>(workspace == KnowledgeRig.Acme ? bindings : []);

        public ValueTask<ContextBinding?> FindAsync(WorkspaceId workspace, string slug, CancellationToken ct) =>
            ValueTask.FromResult(workspace == KnowledgeRig.Acme ? bindings.FirstOrDefault(b => b.Slug == slug) : null);
    }
}
