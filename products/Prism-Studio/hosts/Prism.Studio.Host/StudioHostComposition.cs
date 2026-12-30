using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Prism.Agents;
using Prism.Agents.Diagnostics;
using Prism.Agents.PrismWorkflow;
using Prism.Gateway;
using Prism.Gateway.Diagnostics;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Running;
using Prism.Studio.Catalogue;
using Prism.Studio.Channels;
using Prism.Studio.Design.Designs;
using Prism.Studio.Extensions;
using Prism.Studio.Identity;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Operate;
using Prism.Studio.Planes;
using Prism.Studio.Planes.InProcess;
using Prism.Studio.Publishing;
using Prism.Studio.Publishing.Runtime;
using Prism.Studio.Runtime;
using Prism.Studio.Runtime.Secrets;
using Prism.Studio.Server;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Credentials;
using Prism.Studio.Workspaces.Policy;
using Prism.Workflows.Messaging.PostgreSql;
using Prism.Workflows.Stores.PostgreSql;

namespace Prism.Studio.Host;

/// <summary>The composition of the host (L11, section 2). The order is the specification: a later registration depends on an earlier one.</summary>
public static class StudioHostComposition
{
    /// <summary>The tag of the checks that <c>/health/live</c> runs.</summary>
    public const string LiveTag = "live";

    /// <summary>The tag of the checks that <c>/health/ready</c> runs.</summary>
    public const string ReadyTag = "ready";

    /// <summary>Prism-Agents' setting of how often its retention pass runs in a host process.</summary>
    public const string AgentsRetentionInterval = "Prism:Agents:Retention:Interval";

    /// <summary>Prism-Agents' login of the role that reads across tenants, which its retention pass and tenant deletions need.</summary>
    public const string AgentsManagementConnection = "Prism:Agents:Stores:PostgreSql:ManagementConnectionString";

    /// <summary>Composes the host for the roles that configuration names. Throws <see cref="StudioConfigurationException"/>, naming each key,
    /// when the configuration is wrong.</summary>
    public static StudioHostSettings AddPrismStudioHost(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var settings = StudioHostSettings.Read(builder.Configuration);
        builder.AddStudioTelemetry();
        var services = builder.Services;
        services.AddSingleton(settings);
        services.AddSingleton(TimeProvider.System);
        services.Configure<HostOptions>(o => o.ShutdownTimeout = settings.ShutdownGrace);

        // Extension packages (T12.2): read first, so that a package that cannot be loaded stops the host before anything starts, and registered
        // once for every role.
        StudioPlugins.Add(services, StudioPlugins.Load(builder.Configuration));

        // Foundations: the data source that every part of the host shares, and the health checks.
        var health = services.AddHealthChecks()
            .AddCheck("prism-studio-live", () => HealthCheckResult.Healthy(), [LiveTag]);
        if (settings.ConnectionString is not null)
        {
            services.AddSingleton(_ => new NpgsqlDataSourceBuilder(settings.ConnectionString) { Name = "prism-studio" }.Build());
            services.AddPrismStudioStores();

            // The schema's version is checked before any work starts (T12.4; L11, section 6), and the key ring is protected at rest by the
            // deployment's key-encryption key or certificate, which Production requires.
            services.Insert(0, ServiceDescriptor.Singleton<IHostedService, StudioSchemaGate>());
            var keyRing = KeyRingProtection.Add(services, builder.Configuration, builder.Environment.IsProduction());

            // Service tokens prove to a component, over HTTP, who Studio acts for, and stand for a run's user (T4.7). The issuer is the design
            // part's public address.
            services.AddPrismStudioServiceTokens(new ServiceTokenOptions { Issuer = Issuer(settings) });
            health.AddCheck<StudioStoreHealthCheck>(StudioStoreHealthCheck.Name, HealthStatus.Unhealthy, [ReadyTag]);

            // The modules, for every role that works on workspaces: design and apps, which serve their routes, and scheduler and channels, which
            // run their leased work over the same services and serve no route of their own (T12.4; L11, sections 2 and 3).
            if (settings.ComposesModules)
            {
                // Development keys stand in for sign-in and API keys until T4.7; the environment Production refuses them.
                var (keys, problems) = DevelopmentKeys.Read(builder.Configuration, builder.Environment.IsProduction());

                // The deployment's policy, which every workspace's can only narrow (L08, section 4.1), is validated at start-up.
                var (policy, policyProblems) = PolicyValidation.Read(builder.Configuration);
                if (problems.Count + policyProblems.Count > 0)
                {
                    throw new StudioConfigurationException([.. problems, .. policyProblems]);
                }

                services.AddPrismStudioOutboxDispatch();
                services.AddPrismStudioWorkspaces(settings.Tenancy, keys, policy);
                services.AddPrismStudioServer();
                services.AddPrismStudioOperate();
                services.AddPrismStudioCatalogue();

                // The gallery's files of templates that the operator adds (T12.2).
                var gallery = new Prism.Studio.Design.Gallery.GalleryOptions();
                builder.Configuration.GetSection(Prism.Studio.Design.Gallery.GalleryOptions.Section).Bind(gallery);
                services.AddSingleton(gallery);
                services.AddPrismStudioDesign();
                services.AddPrismStudioPublishing();

                // The runtime's routes (L09, section 7): published artefacts for a runtime host that reads them over HTTP (T12.3).
                if (settings.Has(HostRoles.Design))
                {
                    var routes = new Prism.Studio.Publishing.Runtime.RuntimeRouteOptions();
                    foreach (var host in settings.Artefacts.RuntimeHosts)
                    {
                        routes.RuntimeHosts.Add(host);
                    }

                    services.AddPrismStudioRuntimeRoutes(routes, Issuer(settings));
                }

                // People sign in to the parts that serve them (L08, section 1; T4.1): sessions, second factors, external sign-in and SCIM.
                services.AddIdentityModule(builder.Configuration, builder.Environment);
            }

            if (settings.Has(HostRoles.Design) && !settings.Has(HostRoles.Apps))
            {
                // A design part that runs apart (T12.3) manages apps and reads their runs through the Apps module's services, without the apps
                // role's followers and triggers, which run in the apps part.
                services.AddPrismStudioApps();
            }

            if (settings.Has(HostRoles.Apps))
            {
                // The apps role serves apps and follows their runs (L07); its runs reach the components through the agent plane.
                services.AddPrismStudioAppsRole();

                // The runtime's routes of the apps part (L09, section 7): a run's identity and its passages, for a runtime host that reads them
                // over HTTP; the same runtime hosts as the design part's.
                var runRoutes = new RunRuntimeRouteOptions();
                foreach (var host in settings.Artefacts.RuntimeHosts)
                {
                    runRoutes.RuntimeHosts.Add(host);
                }

                services.AddPrismStudioRunRuntimeRoutes(runRoutes, Issuer(settings));

                // Channels (T9.6): their routes and the platforms' webhooks, where apps are served.
                services.AddPrismStudioChannels(builder.Configuration);
            }

            if (settings.Has(HostRoles.Scheduler) && !settings.Has(HostRoles.Apps))
            {
                // The role scheduler apart from apps (L11, section 3): the dispatch of schedules and their runs, under the lease schedule-dispatch,
                // which an apps instance beside it also takes, so a time fires once whichever holds it.
                services.AddPrismStudioApps();
                Prism.Studio.Apps.Triggers.TriggersServiceCollectionExtensions.AddPrismStudioTriggerWork(services);
            }

            if (settings.Has(HostRoles.Channels))
            {
                // The role channels starts and follows the runs of the platforms' messages and holds the connections of the platforms that need
                // one (L07, section 10).
                services.AddPrismStudioApps();
                services.AddPrismStudioChannelsRole(builder.Configuration);
            }

            if (keyRing.Count > 0)
            {
                throw new StudioConfigurationException(keyRing);
            }
        }

        // The components, lowest first. Each is registered once and shared by everything above it.
        if (settings.LoadsComponents)
        {
            AddComponents(builder, settings, health);


            // Prism AI Workflow's routes that describe its document format, behind Studio's authorisation, where builders are served (STU-DEP-3).
            if (settings.ConnectionString is not null && settings.Has(HostRoles.Design))
            {
                services.AddWorkflowFormatRoutes();
            }
        }

        // The planes bound over HTTP (T12.3; L06, section 1), each in place of its in-process binding, for the roles that use planes: a host with
        // design alone and every plane over HTTP loads no component at all (L11, section 2).
        if (settings.UsesHttpPlanes && settings.ConnectionString is not null)
        {
            HttpPlaneComposition.Add(services, settings);
        }

        if (settings.LoadsComponents || (settings.UsesHttpPlanes && settings.ConnectionString is not null))
        {
            AddPlaneHealth(services, settings, health);

            // The saga of a workspace's life runs where the Workspaces module and the planes both are, in process or over HTTP (L06, section 6;
            // L11, the job workspace-saga): a deployment whose parts run apart provisions its workspaces too. Its lease keeps one pass at a time.
            if (settings.ConnectionString is not null && (settings.Has(HostRoles.Design) || settings.Has(HostRoles.Apps)))
            {
                services.AddPrismStudioWorkspaceSaga();
            }
        }

        // A runtime host serves the components' APIs to the planes of the parts that run apart from it (T12.3).
        if (settings.ServesComponentApis && settings.LoadsComponents)
        {
            ComponentApiComposition.Add(builder, settings);
        }

        // The chat platforms moved from Prism-RAG (T9.6), where channels are served or followed; their HTTP calls go through the guarded client, the
        // runtime pack's where it runs, else one with the same outbound settings.
        if (settings.ConnectionString is not null && (settings.Has(HostRoles.Apps) || settings.Has(HostRoles.Channels)))
        {
            var platforms = new StudioPluginBuilder(services);
            foreach (var plugin in new IStudioPlugin[]
                     {
                         new Prism.Studio.Plugins.Channels.SlackPlugin(), new Prism.Studio.Plugins.Channels.TeamsPlugin(), new Prism.Studio.Plugins.Channels.TelegramPlugin(),
                         new Prism.Studio.Plugins.Channels.DiscordPlugin(), new Prism.Studio.Plugins.Channels.WhatsAppPlugin(),
                     })
            {
                plugin.Register(platforms);
            }

            var outbound = new OutboundHttpOptions();
            builder.Configuration.GetSection(OutboundHttpOptions.Section).Bind(outbound);
            services.TryAddSingleton(_ => new GuardedHttpClientFactory(outbound));

        }

        // A design part apart from the runtime (T12.3) registers and tries tools: it needs the tool sources for their settings' schemas, their
        // checks, their built-in tools and their trials, and the guarded outbound client a trial calls through, though it never builds an agent.
        if (settings.Has(HostRoles.Design) && !settings.Has(HostRoles.Runtime))
        {
            var outbound = new OutboundHttpOptions();
            builder.Configuration.GetSection(OutboundHttpOptions.Section).Bind(outbound);
            services.TryAddSingleton(_ => new GuardedHttpClientFactory(outbound));
            services.TryAddEnumerable(ServiceDescriptor.Singleton<Prism.Studio.Extensions.IToolSource, Prism.Studio.Runtime.Tools.BuiltinToolSource>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<Prism.Studio.Extensions.IToolSource, Prism.Studio.Runtime.Tools.HttpToolSource>(sp =>
                new Prism.Studio.Runtime.Tools.HttpToolSource(sp.GetRequiredService<GuardedHttpClientFactory>())));
            var tools = new StudioPluginBuilder(services);
            foreach (var plugin in ToolPlugins())
            {
                plugin.Register(tools);
            }
        }

        // Prism-RAG is optional (STU-CTX-1): the context plane is composed only when the deployment enables it (T10.1), and otherwise is the null
        // one, with nothing of Prism-RAG or of the plane's package loaded. Its health is never a readiness check (L06, section 8).
        if (settings.ContextEnabled && settings.ConnectionString is not null)
        {
            ContextPlaneComposition.Add(builder, settings.Has(HostRoles.Runtime));
        }

        services.TryAddSingleton<IContextPlane>(NullContextPlane.Instance);

        return settings;
    }

    private static void AddComponents(WebApplicationBuilder builder, StudioHostSettings settings, IHealthChecksBuilder health)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        var connection = settings.ConnectionString!;

        // The components' own sections (Prism:Gateway:*, Prism:Agents:*) keep their own settings; the shared connection string fills
        // only what they leave empty.
        // Prism Gateway, on the shared data source; the providers a deployment names in Prism:Gateway:Connections. A workspace's connection may
        // name an address of its own only on the public internet, over https on port 443 (PublicEndpointGuard: loopback, private, link-local and
        // the other non-public ranges are refused, checked again on every address the name resolves to); without a guard the gateway refuses
        // every address a workspace names, even a provider's own. A model on the operator's network is a deployment connection instead.
        services.AddPrismGateway(configuration)
            .AddPostgreSqlStores(configuration, o => o.ConnectionString ??= connection)
            .AddAnthropic()
            .AddOpenAI()
            .AddOllama();
        // An instance, port 443 alone: registered by type, the container would choose the constructor of ports and give it none.
        services.Replace(ServiceDescriptor.Singleton<Prism.Gateway.Hosting.IEndpointGuard>(new Prism.Gateway.Security.PublicEndpointGuard()));
        health.AddPrismGatewayStore();

        // The host's secret provider, which every component reads, with Studio's own in front: a workspace's secret that Studio wrote is read
        // from it, and every other reference from the provider the operator fills (L08, section 5; T4.7).
        StudioSecrets.PutInFront(services);

        // Prism-Agents, on Prism AI Workflow's durable run host, both on PostgreSQL. Its retention pass, which also carries out a tenant's
        // deletion once its grace period has passed, runs in this process every hour unless the deployment sets its own interval: without it,
        // a workspace's deletion would wait for Prism-Agents for ever (T4.5). The pass reads across tenants, which needs Prism-Agents' management
        // login; without one it could only fail, and is left off.
        if (string.IsNullOrEmpty(configuration[AgentsRetentionInterval]) && !string.IsNullOrEmpty(configuration[AgentsManagementConnection]))
        {
            builder.Configuration.AddInMemoryCollection([new(AgentsRetentionInterval, "01:00:00")]);
        }

        var agents = services.AddPrismAgents(configuration);
        agents.AddPostgreSqlStores(configuration, o => o.ConnectionString ??= connection);

        // Prism-Agents' MCP client (T12.4; the item of T8.3): the catalogue's MCP servers are refreshed and their tools given to agents where
        // Prism-Agents is in process. The hosts a workspace may register a server at are Prism:Agents:Tools:McpServerHosts.
        agents.AddMcpTools(configuration);
        agents.UsePrismWorkflowHost(configuration, host =>
        {
            host.ConfigureServices(s => s.AddPostgreSqlStores(connection).AddPostgreSqlMessaging());
            host.MigrateSchemaWith(async (owner, ct) => (await new WorkflowMigrator(owner).MigrateAsync(ct)).Applied);
        });
        agents.UseStudioComponentIdentity();
        health.AddPrismAgentsHealthChecks();

        // The runtime pack (L05): the role runtime resolves published plans into Prism-Agents' definitions, reading artefacts from Studio's
        // store; its outbound calls follow Prism:Studio:Http:Outbound.
        if (settings.Has(HostRoles.Runtime))
        {
            // The hosts a flow's HTTP node and an HTTP tool reach at run time are those the workspace's policy in force allows (L08, section
            // 4.4), judged as publication judges them (CNV-608): registered before the runtime pack, whose own default allows every host. The
            // workspace's policy is read from Studio's schema; a runtime that reads artefacts over HTTP does not reach it, and holds the
            // deployment's policy alone, from its own Prism:Studio:Policy.
            var (deployment, policyProblems) = PolicyValidation.Read(configuration);
            if (policyProblems.Count > 0)
            {
                throw new StudioConfigurationException(policyProblems);
            }

            var readsStudio = settings.Artefacts.Reader != ArtefactReaderKind.Http;
            services.AddSingleton<Prism.Studio.Runtime.Flows.IFlowHostPolicy>(sp => new WorkspaceFlowHostPolicy(
                sp.GetService<PostgreSqlPolicyStore>() is { } store ? new WorkspaceHostPolicy(store, sp.GetRequiredService<TimeProvider>())
                : readsStudio ? new WorkspaceHostPolicy(new PostgreSqlPolicyStore(sp.GetRequiredService<StudioDataSource>(), deployment, []), sp.GetRequiredService<TimeProvider>())
                : new WorkspaceHostPolicy(deployment)));

            // The tool plugins (ToolPlugins) are its tool sources.
            services.AddPrismStudioRuntime(r =>
            {
                r.UsePostgreSqlArtefacts()
                    .ConfigureOutbound(o => configuration.GetSection(OutboundHttpOptions.Section).Bind(o));
                foreach (var plugin in ToolPlugins())
                {
                    r.AddPlugin(plugin);
                }

                // Published artefacts read from the design part's runtime routes (L09, section 7; T12.3), behind the same cache: a version read once
                // keeps building while the design part is down.
                if (settings.Artefacts.Reader == ArtefactReaderKind.Http)
                {
                    HttpPlaneComposition.AddArtefactReader(services, settings);
                    r.UseArtefacts(sp => sp.GetRequiredService<Prism.Studio.Planes.Http.HttpPublishedArtifactReader>());

                    // A run's identity and its passages from the apps part's runtime routes, where no module of this host has them over
                    // Studio's schema: without them a split runtime's knowledge retrieves nothing for an app's run and cites nothing (T10.5).
                    if (!settings.ComposesModules)
                    {
                        HttpPlaneComposition.AddRunReaders(services, settings);
                    }
                }
            });

            // The runtime's redactor needs content encrypted at rest under Prism-Agents' durable host, so that a waiting call's arguments survive a
            // restart exactly (Prism-Agents' ADR-017). The content keys are Studio's (T4.7): a data key for each workspace, wrapped by the host's
            // Data Protection key ring in PostgreSQL. A configured master key chooses Prism-Agents' development provider instead, which
            // production refuses.
            if (settings.ContentKey is { } key)
            {
                agents.UseDevelopmentKeyProvider(key);
            }
            else
            {
                agents.UseKeyProvider<StudioContentKeyProvider>();
            }

            // A run that resumes elsewhere retrieves as its user with a service token of Studio's.
            services.Replace(ServiceDescriptor.Singleton<Prism.Agents.Security.IUserTokenProvider, StudioUserTokenProvider>());
        }

        // The planes over them: every module reaches a component only through these (L06, section 2.1). Each is a readiness check of the
        // roles that load the components, run by the components' own checks (L06, section 8).
        services.AddStudioInProcessPlanes();

        // The audit records that a design part running apart wrote to the outbox are delivered here, where the agent plane is in process (T4.8).
        services.AddHostedService<AuditDeliveryService>();

        // Test publications' artefacts expire an hour after they are written; the sweep deletes them, sparing a test run that still waits (T6.6).
        services.AddHostedService<ArtefactSweepService>();
        services.AddSingleton<ComponentHealth>();
    }

    // Each plane's check carries the tags of the host's roles that need it (L11, section 2), so that /health/ready/{role} leaves out a plane a role
    // does not need: a stopped gateway makes design unready and leaves apps ready. The context plane is never a readiness check. Over HTTP the check
    // asks the component's readiness at its address, and an open circuit reads as unready.
    private static void AddPlaneHealth(IServiceCollection services, StudioHostSettings settings, IHealthChecksBuilder health)
    {
        _ = services;
        health.Add(new HealthCheckRegistration(PlaneHealthCheck.NameOf("model"), sp => new PlaneHealthCheck(sp.GetRequiredService<IModelPlane>()), HealthStatus.Unhealthy,
            [ReadyTag, .. RoleTags(settings, HostRoles.Design | HostRoles.Runtime)]));
        health.Add(new HealthCheckRegistration(PlaneHealthCheck.NameOf("agent"), sp => new PlaneHealthCheck(sp.GetRequiredService<IAgentPlane>()), HealthStatus.Unhealthy,
            [ReadyTag, .. RoleTags(settings, AllRoles)]));
        health.Add(new HealthCheckRegistration(PlaneHealthCheck.NameOf("run"), sp => new PlaneHealthCheck(sp.GetRequiredService<IRunPlane>()), HealthStatus.Unhealthy,
            [ReadyTag, .. RoleTags(settings, AllRoles)]));
    }

    /// <summary>The issuer of the host's service tokens: the design part's public address.</summary>
    internal static string Issuer(StudioHostSettings settings) => settings.PublicAddress?.ToString().TrimEnd('/') ?? "https://studio.invalid";

    /// <summary>The roles whose readiness a plane belongs to: every role but context, which needs only Prism-RAG.</summary>
    // The tool plugins moved from Prism-RAG (T7.5): web search and pages, email, reference search and SQL.
    private static IStudioPlugin[] ToolPlugins() =>
    [
        new Prism.Studio.Plugins.Tools.Web.WebToolsPlugin(), new Prism.Studio.Plugins.Tools.Email.EmailToolPlugin(),
        new Prism.Studio.Plugins.Tools.Scholar.ScholarToolsPlugin(), new Prism.Studio.Plugins.Tools.Sql.SqlToolPlugin(),
    ];

    private const HostRoles AllRoles = HostRoles.Design | HostRoles.Apps | HostRoles.Runtime | HostRoles.Scheduler | HostRoles.Channels;

    /// <summary>The tag of the checks of one role's readiness.</summary>
    public static string ReadyTagOf(HostRoles role) => "ready:" + role.ToString().ToLowerInvariant();

    private static IEnumerable<string> RoleTags(StudioHostSettings settings, HostRoles needing) =>
        Enum.GetValues<HostRoles>().Where(r => r is not HostRoles.None && (needing & r) == r && settings.Has(r)).Select(ReadyTagOf);

    /// <summary>Maps what every host serves, <c>/health/live</c> and <c>/health/ready</c>; with the roles <c>design</c> or <c>apps</c> Studio's API
    /// and its description; and with the role <c>design</c> the web client, when its build is installed (T13.1).</summary>
    public static WebApplication MapPrismStudioHost(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var hostSettings = app.Services.GetService<StudioHostSettings>();

        // Behind a proxy that ends TLS (Prism:Studio:Http:ForwardedHeaders): the scheme, the host and the caller's address are the caller's before
        // anything reads them. Nothing unless the deployment names its proxies; a header from any other address is ignored.
        app.UsePrismStudioForwardedHeaders(hostSettings?.ForwardedHeaders);

        // Studio's routes are served by design and apps; scheduler and channels compose the modules for their work and serve none (T12.4).
        var serves = app.Services.GetService<StudioTenancyOptions>() is not null
                     && (hostSettings is null || hostSettings.Has(HostRoles.Design) || hostSettings.Has(HostRoles.Apps));
        var webClient = app.Services.GetService<StudioHostSettings>()?.Has(HostRoles.Design) == true ? StudioWebClient.Locate(app.Configuration) : null;
        if (serves)
        {
            app.UsePrismStudioProblems();
            if (app.Services.GetService<Microsoft.AspNetCore.Authentication.IAuthenticationSchemeProvider>() is not null)
            {
                app.UseAuthentication();
            }

            app.UsePrismStudioWorkspaces();
            app.MapPrismStudioServer();
            if (app.Services.GetService<Prism.Workflows.Dsl.Hosting.DslRegistry>() is not null)
            {
                app.MapWorkflowFormatRoutes();
            }
        }

        if (webClient is not null)
        {
            app.UsePrismStudioWebClient(webClient);
        }

        // The components' APIs, on a runtime host that serves them to the planes of the other parts (T12.3).
        if (app.Services.GetService<StudioHostSettings>() is { ServesComponentApis: true, LoadsComponents: true })
        {
            ComponentApiComposition.Map(app, serves);
        }

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = r => r.Tags.Contains(LiveTag) });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains(ReadyTag) || r.Tags.Contains(LiveTag) });

        // One role's readiness (L11, section 4): the process, Studio's database, and the planes that role needs; a role the host does not have
        // answers 404.
        var settings = app.Services.GetService<StudioHostSettings>();
        foreach (var role in Enum.GetValues<HostRoles>().Where(r => r is not HostRoles.None && settings?.Has(r) == true))
        {
            var tag = ReadyTagOf(role);
            app.MapHealthChecks("/health/ready/" + role.ToString().ToLowerInvariant(), new HealthCheckOptions
            {
                Predicate = r => r.Tags.Contains(LiveTag) || r.Name == StudioStoreHealthCheck.Name || r.Tags.Contains(tag),
            });
        }
        return app;
    }
}
