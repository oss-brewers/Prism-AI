using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Kernel;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Credentials;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>A context plane on Studio's real stores and service tokens, over a migrated database, with two bindings of workspace acme to a recorded
/// Prism-RAG host: <c>remote</c> over HTTP at its address, which the operator's list allows, and <c>local</c> in process through its pipeline.</summary>
public sealed class ContextRig : IAsyncDisposable
{
    public static readonly WorkspaceId Acme = new("acme"), Globex = new("globex");

    /// <summary>The binding over HTTP and the binding in process.</summary>
    public const string Remote = "remote", Local = "local";

    private ContextRig(RecordedRagHost rag, ServiceProvider services, string owner)
    {
        Rag = rag;
        Services = services;
        Owner = owner;
    }

    public RecordedRagHost Rag { get; }

    public ServiceProvider Services { get; }

    public string Owner { get; }

    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    /// <summary>The secrets the credential reader answers, by name; each read is counted.</summary>
    public Credentials Secrets { get; } = new();

    public IContextPlane Plane => Services.GetRequiredService<IContextPlane>();

    public ContextTransport Transport => Services.GetRequiredService<ContextTransport>();

    public PostgreSqlContextBindings Bindings => Services.GetRequiredService<PostgreSqlContextBindings>();

    /// <summary>Ana, a builder of acme, in two groups.</summary>
    public static Principal Ana => new Principal(Acme, "user:ana", PrincipalKind.User) { Groups = ["finance", "support"] }.WithPermissions(PermissionMap.For(WorkspaceRole.Builder));

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<ContextRig> CreateAsync(PostgreSqlFixture postgres, Action<ContextPlaneOptions>? configure = null, bool embed = true)
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("""
                INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES
                    ('acme', 'acme', 'active', gen_random_uuid(), now(), now()), ('globex', 'globex', 'active', gen_random_uuid(), now(), now())
                """, connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        var rag = await RecordedRagHost.StartAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Studio:Planes:Context:AllowedEndpoints:0"] = rag.Address.ToString(),
            ["Prism:Studio:Planes:Context:RetryDelay"] = "00:00:00.010",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create(app));
        services.AddPrismStudioStores();
        services.AddSingleton(new ServiceTokenOptions { Issuer = RecordedRagHost.Issuer });
        services.AddSingleton<IServiceTokenSource, ServiceTokenSource>();
        var rig = default(ContextRig);
        services.AddSingleton<IWorkspaceSecretReader>(_ => rig!.Secrets);
        if (embed)
        {
            services.AddSingleton(rag.Embedded);
        }

        services.AddPrismStudioContextPlane(configuration);
        if (configure is not null)
        {
            services.PostConfigureContextOptions(configure);
        }

        rig = new ContextRig(rag, services.BuildServiceProvider(), owner);
        rag.VerifyingKey = (await rig.Services.GetRequiredService<SigningKeyRing>().CurrentAsync(Ct)).Key;
        await rig.Bindings.AddAsync(Acme, new ContextBinding(Remote, "Remote knowledge", ContextBindingMode.Http) { Endpoint = rag.Address }, "user:ada", Ct);
        await rig.Bindings.AddAsync(Acme, new ContextBinding(Local, "Local knowledge", ContextBindingMode.InProcess), "user:ada", Ct);
        return rig;
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await Rag.DisposeAsync();
    }

    /// <summary>Secrets by name, read at each call.</summary>
    public sealed class Credentials : IWorkspaceSecretReader
    {
        public ConcurrentDictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public int Reads => _reads;

        private int _reads;

        public ValueTask<string> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct)
        {
            Interlocked.Increment(ref _reads);
            return Values.TryGetValue($"{workspace.Value}/{name}", out var value)
                ? ValueTask.FromResult(value)
                : throw new PlaneException(StudioErrors.Create(StudioErrors.NotFound, $"No secret '{name}'."));
        }
    }
}

internal static class ContextRigServices
{
    /// <summary>Changes the plane's options after they were read from configuration.</summary>
    public static void PostConfigureContextOptions(this IServiceCollection services, Action<ContextPlaneOptions> configure)
    {
        var options = (ContextPlaneOptions)services.Single(d => d.ServiceType == typeof(ContextPlaneOptions)).ImplementationInstance!;
        configure(options);
    }
}
