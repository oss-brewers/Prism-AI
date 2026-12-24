using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Security;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;
using Prism.Gateway;
using Prism.Workflows.Messaging.PostgreSql;
using Prism.Workflows.Stores.PostgreSql;
using AgentsStoreOptions = Prism.Agents.Stores.PostgreSql.PostgreSqlStoreOptions;

namespace Prism.Agents.Host;

/// <summary>The reference host's composition of Prism-Agents (design 11, section 10; WP-8.5), in the one place that the host and the command-line
/// tool in its image both call: <c>prism-agents</c>, given <c>--host /app/Prism.Agents.Host.dll</c> (or <c>PRISM_AGENTS_HOST</c>), composes the same
/// container, so that <c>migrate</c> migrates the run host's schema too, and <c>tenants</c>, <c>trace</c> and <c>sandbox probe</c> work with what the
/// host's runs work with. It touches no type of ASP.NET Core: authentication, the routes and the console are the host's (Program.cs).
/// <list type="bullet">
/// <item>Prism Gateway in process, the model access layer (decision D14): the Anthropic and OpenAI providers and endpoints that speak OpenAI's
/// protocol, each connection named in <c>Prism:Gateway:Connections</c> and its key read from <c>Prism:Gateway:Secrets:&lt;name&gt;</c>;</item>
/// <item>the tenant from the token's <c>prism_tenant</c> claim, and the permissions from its <c>prism_permission</c> claims
/// (<see cref="ClaimsPermissionAuthorizer"/>);</item>
/// <item>the PostgreSQL stores (the runtime role's connection, and the management role's for the reads across tenants, R-25) and the Prism AI
/// Workflow run host on PostgreSQL over the runtime role's connection, with its schema migrated by <c>prism-agents migrate</c>;</item>
/// <item>the example tools and the agents declared under <c>Prism:Agents:Agents:&lt;name&gt;</c>;</item>
/// <item>the remote sandbox provider when <c>Prism:Agents:Sandbox:Remote:Url</c> names an executor.</item>
/// </list>
/// With no connection string, the stores and the run host stay in memory, which the runtime refuses in production.</summary>
public sealed class PrismAgentsHostComposition : IPrismAgentsComposition
{
    /// <inheritdoc />
    public void Compose(PrismAgentsBuilder agents, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(configuration);
        var services = agents.Services;
        var settings = HostSettings.From(configuration);
        services.TryAddSingleton(settings);

        // Prism Gateway in process. The default connections "anthropic" and "openai" need no entry; "Provider": "openai-compatible" names others.
        services.AddPrismGateway(configuration)
            .AddAnthropic()
            .AddOpenAI()
            .AddModelProvider<Prism.Gateway.Providers.OpenAI.OpenAICompatibleModelProvider>()
            .UseOfflineModelWhenEnabled(configuration);

        // Whose call it is, and what the caller may do.
        agents.UseTenantResolver(TenantResolvers.FromClaim(settings.TenantClaim));
        services.Replace(ServiceDescriptor.Singleton<IPermissionAuthorizer>(sp => new ClaimsPermissionAuthorizer(sp.GetRequiredService<HostSettings>())));

        // The stores and the durable run host, on PostgreSQL when a connection is configured.
        var connection = configuration[$"{AgentsStoreOptions.SectionName}:ConnectionString"];
        if (!string.IsNullOrWhiteSpace(connection))
        {
            agents.AddPostgreSqlStores(configuration);
        }

        agents.UsePrismWorkflowHost(configuration, host =>
        {
            if (!string.IsNullOrWhiteSpace(connection))
            {
                host.ConfigureServices(s => s.AddPostgreSqlStores(connection).AddPostgreSqlMessaging());
            }

            // prism-agents migrate runs it with the owner's connection, after the schema prism_agents.
            host.MigrateSchemaWith(async (owner, ct) => (await new WorkflowMigrator(owner).MigrateAsync(ct)).Applied);
        });

        // The agents: the example tools by name, and every agent declared in configuration.
        agents.AddExampleTools().AddDeclarativeAgents(configuration);

        // Code execution, through the executor service, when one is configured.
        if (!string.IsNullOrWhiteSpace(configuration["Prism:Agents:Sandbox:Remote:Url"]))
        {
            agents.AddRemoteSandbox(configuration);
        }
    }
}
