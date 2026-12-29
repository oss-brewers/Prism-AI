using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Gateway;
using PrismRag.Abstractions.Models;

namespace PrismRag.Infrastructure.Models;

/// <summary>The path to a model of the hosts: Prism Gateway, the only one from C2.3.</summary>
public static class ModelPathRegistration
{
    /// <summary>The setting that chooses the gateway's store: <c>postgresql</c> (the default) or <c>memory</c>, for tests.</summary>
    public const string StoreKey = "Prism:Rag:Models:Store";

    /// <summary>The gateway's application role, which its migrations create: no login, and no bypass of row-level security.</summary>
    public const string GatewayApplicationRole = "prism_gateway_app";

    private const string GatewayStoreSection = "Prism:Gateway:Stores:PostgreSql";

    /// <summary>
    /// Reads <c>Prism:Rag:Models</c>, adds Prism Gateway with its PostgreSQL stores (or the in-memory ones, for tests) and
    /// what Prism-RAG gives it, and makes <see cref="GatewayModelResolver"/> the <see cref="IModelResolver"/>.
    /// </summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configuration">The host's configuration.</param>
    /// <returns>The services.</returns>
    public static IServiceCollection AddPrismRagModelPath(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(Read(configuration));
        // What Prism-RAG gives the gateway (C2.2): its secret store, outbound guard, redaction, authorisation and audit.
        var gateway = services.AddPrismGateway(configuration)
            .UseSecretProvider<SecretStoreProvider>()
            .UseEndpointGuard<OutboundEndpointGuard>()
            .UseRedactor<GatewayRedactor>()
            .UseAuthorizer<KnowledgeGatewayAuthorizer>()
            .UseAuditSink<GatewayAuditToSink>()

            // The providers a connection may name; the connections themselves are the operator's (Prism:Gateway:Connections)
            // or a tenant's, through the gateway's management API (C2.3).
            .AddModelProvider<Prism.Gateway.Providers.OpenAI.OpenAIModelProvider>()
            .AddModelProvider<Prism.Gateway.Providers.OpenAI.OpenAICompatibleModelProvider>()
            .AddModelProvider<Prism.Gateway.Providers.Ollama.OllamaModelProvider>()
            .AddModelProvider<Prism.Gateway.Providers.Anthropic.AnthropicModelProvider>();
        // A host without a database (a check of its configuration, a tool) keeps the gateway's stores in memory.
        var connection = configuration[GatewayStoreSection + ":ConnectionString"] ?? configuration.GetConnectionString(Persistence.PersistenceOptions.ConnectionStringName);
        if (!string.Equals(configuration[StoreKey], "memory", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(connection))
        {
            // The gateway's stores live in Prism-RAG's database, in the gateway's own schema, unless they are given another.
            // On Prism-RAG's own connection, Prism-RAG's transport policy for it governs: the gateway's check of TLS applies
            // to a database given to the gateway alone, unless the operator sets the check either way.
            var ownConnection = !string.IsNullOrWhiteSpace(configuration[GatewayStoreSection + ":ConnectionString"]);
            var transportSet = configuration[GatewayStoreSection + ":AllowInsecureTransport"] is { Length: > 0 };
            gateway.AddPostgreSqlStores(configuration, options =>
            {
                if (options.ConnectionString is null && configuration.GetConnectionString(Persistence.PersistenceOptions.ConnectionStringName) is { Length: > 0 } platform)
                {
                    // Prism-RAG's connection is the owner's, as Prism-RAG drops to its own application role per session; the
                    // gateway's sessions start in the gateway's, so that its row-level security holds and its guard, which
                    // refuses a role that can bypass it, passes. A reset of a pooled session keeps the role it started with.
                    options.ConnectionString = InGatewayRole(platform);
                }

                if (!ownConnection && !transportSet)
                {
                    options.AllowInsecureTransport = true;
                }
            });
        }

        services.TryAddScoped<IModelResolver, GatewayModelResolver>();

        // The token counters, by the tokenizer a model's description names (the Models module registered them until C2.3).
        services.TryAddSingleton<PrismRag.Abstractions.Models.ITokenCounterProvider, Text.TokenCounterProvider>();
        return services;
    }

    /// <summary>The connection string with the gateway's application role as the role its sessions start in.</summary>
    /// <param name="connectionString">Prism-RAG's connection string.</param>
    /// <returns>The connection string the gateway's stores take.</returns>
    public static string InGatewayRole(string connectionString)
    {
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
        var role = "-c role=" + GatewayApplicationRole;
        builder.Options = string.IsNullOrWhiteSpace(builder.Options) ? role : builder.Options + " " + role;
        return builder.ConnectionString;
    }

    /// <summary>The settings.</summary>
    public static GatewayModelOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetSection(GatewayModelOptions.Section).Get<GatewayModelOptions>() ?? new GatewayModelOptions();
    }
}
