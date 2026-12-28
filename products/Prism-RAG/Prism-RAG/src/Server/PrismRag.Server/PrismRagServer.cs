using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Hosting;
using PrismRag.Access;
using PrismRag.Compilation;
using PrismRag.Connectors;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Localization;
using PrismRag.Infrastructure.Models;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion;
using PrismRag.Knowledge;
using PrismRag.Memory;
using PrismRag.Platform;
using PrismRag.Retrieval;
using PrismRag.Server.ExternalRetrieval;
using PrismRag.Server.Mcp;
using PrismRag.Templates;
using Scalar.AspNetCore;

namespace PrismRag.Server;

/// <summary>
/// Prism-RAG in a host of its own or in another (L11, section 2): <see cref="AddPrismRag"/> registers the engine and its
/// modules once; <see cref="UsePrismRag"/> adds the request pipeline; <see cref="MapPrismRag"/> maps the route groups the
/// host wants, behind its own policy; <see cref="MapPrismRagMcp"/> maps the MCP server. The reference API host is these
/// four calls.
/// </summary>
public static partial class PrismRagServer
{
    /// <summary>The name of the API description document, and so the version in its path.</summary>
    public const string OpenApiDocument = "v1";

    /// <summary>
    /// Registers Prism-RAG: options, the infrastructure, the nine modules, the model path through Prism Gateway, the MCP
    /// server and the API conventions; then what <paramref name="configure"/> supplies in place of the defaults.
    /// </summary>
    /// <param name="builder">The host's builder; the modules read its configuration and environment.</param>
    /// <param name="configure">Chooses the plugins, the authentication and the host interfaces.</param>
    public static IHostApplicationBuilder AddPrismRag(this IHostApplicationBuilder builder, Action<PrismRagBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var rag = new PrismRagBuilder(builder.Services);
        configure?.Invoke(rag);

        var services = builder.Services;
        var configuration = builder.Configuration;
        services.AddSingleton(rag.Choices);
        services.AddPrismRagHost(configuration, builder.Environment, HostKind.Api, rag.Choices.Catalog);

        // A request ends with 503 at once while the database does not answer, not after each command's timeout (D-R1-03).
        services.AddPrismRagDatabaseAvailability();
        services.AddAccessModule(configuration, builder.Environment);
        services.AddPlatformModule();
        services.AddPrismRagModelPath(configuration);
        services.AddKnowledgeModule(configuration);
        services.AddIngestionModule(configuration);
        services.AddRetrievalModule(configuration);
        services.AddCompilationModule(configuration);
        services.AddMemoryModule(configuration);
        services.AddTemplatesModule(configuration);
        services.AddConnectorsModule(configuration);
        services.AddPrismRagMcpServer(configuration);
        services.AddPrismRagApiConventions();
        services.AddPrismRagWebSecurity(configuration);
        if (ProxyHeaders.IsConfigured(configuration))
        {
            ProxyHeaders.Configure(services, configuration);
        }

        // A body with a property the request does not have is refused (FR-API-002), not silently ignored.
        services.ConfigureHttpJsonOptions(json => json.SerializerOptions.UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow);

        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            // The trace id is what a user quotes and an operator searches for; it is in every problem.
            context.ProblemDetails.Extensions[ProblemMapping.TraceIdExtension] = Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier;

            if (context.Exception is not null && context.ProblemDetails.Status is >= 400 and < 500)
            {
                // A body that cannot be read as the request is the caller's mistake (FR-API-002): a validation problem with
                // the property it names, not an unexpected error, which would send the caller looking for a fault here.
                context.ProblemDetails.Detail = "The request cannot be read: a property it does not have, or a value of the wrong type.";
                context.ProblemDetails.Extensions[ProblemMapping.CodeExtension] = ApiErrorCodes.RequestInvalid;
                context.ProblemDetails.Extensions.Remove("exception");
            }
            else if (context.Exception is not null)
            {
                // Whatever was thrown, the caller learns the same thing: something went wrong here, and under which trace.
                context.ProblemDetails.Title = ProblemMapping.UnexpectedTitle;
                context.ProblemDetails.Detail = ProblemMapping.UnexpectedDetail;
                context.ProblemDetails.Extensions[ProblemMapping.CodeExtension] = ProblemMapping.UnexpectedCode;
                context.ProblemDetails.Extensions.Remove("exception");
            }

            // A client decides by the code and by whether the same request may succeed later (L10, section 7); a problem
            // that already says, such as one Prism Gateway gave, keeps what it says.
            context.ProblemDetails.Extensions.TryAdd(ProblemMapping.RetryableExtension, ProblemMapping.IsRetryable(context.ProblemDetails.Status));

            // The title in the language of the request; the code stays the same in every language (FR-ADM-013).
            ProblemMapping.Localise(context.ProblemDetails, CultureInfo.CurrentUICulture);
        });
        services.AddOpenApi(OpenApiDocument, options =>
        {
            options.AddDocumentTransformer<PrismRagOpenApiTransformer>();
            options.AddOperationTransformer<AlternateResponseTransformer>();
            options.AddOperationTransformer<PageRequestTransformer>();
            options.AddOperationTransformer<RouteParameterTransformer>();
            options.AddOperationTransformer<StreamedBodyTransformer>();
            options.AddOperationTransformer<DeprecationTransformer>();
            options.AddSchemaTransformer<StronglyTypedIdSchemaTransformer>();

            // An id is written in place as a string, and any JSON value in place as an unconstrained schema, not as a
            // shared component: a generated client would otherwise make each id, and the JSON value, a class of its own.
            options.CreateSchemaReferenceId = type => StronglyTypedIdSchemaTransformer.IsStronglyTypedId(type.Type) || IsJsonValue(type.Type) ? null : OpenApiOptions.CreateDefaultSchemaReferenceId(type);
        });

        rag.Apply(services);
        return builder;
    }

    /// <summary>
    /// Adds Prism-RAG's request pipeline: the language, the security headers, forwarded headers, the exception handler,
    /// database availability, deprecation headers, CORS, authentication when the host asked for Prism-RAG's own, the
    /// principal, request limits, the tenant and authorization.
    /// </summary>
    public static WebApplication UsePrismRag(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var choices = app.Services.GetRequiredService<PrismRagChoices>();

        // The language of a request's texts comes first, so that every problem, those of the exception handler too, is in it.
        app.UsePrismRagLanguage();
        if (!app.Environment.IsDevelopment() && RequestProtection.AllowsPlainHttp(app.Configuration, app.Environment))
        {
            LogPlainHttp(app.Logger, RequestProtection.AllowPlainHttpSetting);
        }

        // First, so that every response carries the security headers, an error's and a static file's included (WP-9.10).
        app.UsePrismRagSecurityHeaders();

        // Behind a reverse proxy, the client's address and scheme are the proxy's to say, and only a known proxy's.
        if (ProxyHeaders.IsConfigured(app.Configuration))
        {
            app.UseForwardedHeaders();
        }

        // The same handler in every environment: an unhandled exception is a problem document, never a stack trace.
        app.UseExceptionHandler(new ExceptionHandlerOptions { SuppressDiagnosticsCallback = _ => false });
        app.UseStatusCodePages();

        // Before authentication, which reads the database: a request that needs a database that does not answer ends with
        // 503 database.unavailable within seconds (D-R1-03, NFR-AVAIL-008).
        app.UsePrismRagDatabaseAvailability();

        // A deprecated operation says so in every answer, an error included (NFR-COMP-001).
        app.UseDeprecationHeaders();

        // Another origin's page may read an answer only when the deployment lists it, and never with the session cookie.
        app.UsePrismRagCors();

        // The tenant is resolved from the credential, so authentication comes first, and authorization after it. A host
        // with an authentication of its own runs it before this pipeline and leaves Prism-RAG's out.
        if (choices.Authentication)
        {
            app.UseAuthentication();
        }

        // A credential names its tenant and its subject, or it is refused; the tenant scope opens from it below.
        app.UseAccessPrincipal();

        // Rate limits are per credential, so they come after authentication.
        app.UsePrismRagRequestLimits();
        app.UseMiddleware<WorkspaceResolutionMiddleware>();

        // Concurrency per tenant for inference and uploads needs the tenant, so it comes after its resolution.
        app.UsePrismRagWorkspaceConcurrency();
        app.UseAuthorization();
        return app;
    }

    /// <summary>
    /// Maps the route groups given under <c>/rag/v1</c>, every one of them behind the authorization policy given if any,
    /// in addition to the permission each route asks for. A route of a group not given is not served.
    /// </summary>
    /// <param name="endpoints">The host's routes.</param>
    /// <param name="groups">The groups to serve.</param>
    /// <param name="authorizationPolicy">A policy of the host that every route of Prism-RAG also needs.</param>
    public static RouteGroupBuilder MapPrismRag(this IEndpointRouteBuilder endpoints, PrismRagRouteGroups groups = PrismRagRouteGroups.All, string? authorizationPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var grouped = new GroupedRouteBuilder(endpoints);
        var root = grouped.MapGroup(string.Empty);
        if (authorizationPolicy is not null)
        {
            root.RequireAuthorization(authorizationPolicy);
        }

        root.MapPrismRagEndpoints();
        root.MapExternalRetrieval();
        endpoints.DataSources.Add(new GroupedEndpointDataSource(grouped.DataSources, groups));
        return root;
    }

    /// <summary>Maps the MCP server at the path given, when the configuration enables it (L10, section 6).</summary>
    public static IEndpointRouteBuilder MapPrismRagMcp(this IEndpointRouteBuilder endpoints, string path = McpServer.Path)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return McpServer.Map(endpoints, endpoints.ServiceProvider.GetRequiredService<IConfiguration>(), path);
    }

    /// <summary>Maps the published description at <c>/openapi/v1.json</c> and its reference pages at <c>/scalar</c> (AR-3).</summary>
    public static IEndpointRouteBuilder MapPrismRagDescription(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapOpenApi("/openapi/{documentName}.json");
        endpoints.MapScalarApiReference("/scalar", options => options.WithOpenApiRoutePattern("/openapi/{documentName}.json").WithTitle("Prism-RAG"));
        return endpoints;
    }

    /// <summary>
    /// Answers <c>/api/v1</c>, the root of the releases before, as <c>/rag/v1</c>: for the reference host, whose callers may
    /// still use the old root. A host that embeds Prism-RAG beside another component does not add it.
    /// </summary>
    public static IServiceCollection AddPrismRagLegacyRoot(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Transient<IStartupFilter, LegacyRootFilter>());
        return services;
    }

    // A JSON value of any shape, such as a canvas or a node type's schema.
    private static bool IsJsonValue(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(System.Text.Json.JsonElement);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "{Setting} is true: sign-in and API keys are accepted over plain HTTP. Use it only for a deployment reached on this machine; put TLS in front of any other.")]
    private static partial void LogPlainHttp(ILogger logger, string setting);

    // Before the host's own pipeline, and so before routing: a request under the old root goes on under the new one.
    private sealed class LegacyRootFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                if (context.Request.Path.StartsWithSegments(EndpointModuleExtensions.LegacyApiRoot, out var rest))
                {
                    context.Request.Path = new PathString(EndpointModuleExtensions.ApiRoot).Add(rest);
                }

                return following(context);
            });
            next(app);
        };
    }
}

/// <summary>
/// What a host chooses for Prism-RAG (L11, section 2): its plugins, whether Prism-RAG authenticates callers itself, and the
/// host interfaces it supplies in place of the defaults.
/// </summary>
public sealed class PrismRagBuilder
{
    private readonly List<Action<IServiceCollection>> _replacements = [];

    internal PrismRagBuilder(IServiceCollection services) => Services = services;

    /// <summary>The host's services.</summary>
    public IServiceCollection Services { get; }

    internal PrismRagChoices Choices { get; } = new();

    /// <summary>Loads the compiled-in plugins of the catalogue given, or of the entry assembly, filtered by the allow-list.</summary>
    public PrismRagBuilder UsePlugins(PluginCatalog? catalog = null)
    {
        Choices.Catalog = catalog;
        return this;
    }

    /// <summary>Authenticates callers with Prism-RAG's own schemes: the issuers' bearer tokens and API keys (L09, section 2).</summary>
    public PrismRagBuilder UseBearerAndKeyAuthentication()
    {
        Choices.Authentication = true;
        return this;
    }

    /// <summary>Decides permissions with the host's authoriser in place of the grants (L09, section 3).</summary>
    public PrismRagBuilder UseAuthorizer<T>()
        where T : class, IKnowledgeAuthorizer => Replace<IKnowledgeAuthorizer, T>();

    /// <summary>Maps a source's principals with the host's directory (L09, section 4).</summary>
    public PrismRagBuilder UsePrincipalDirectory<T>()
        where T : class, IPrincipalDirectory => Replace<IPrincipalDirectory, T>();

    /// <summary>Sends audit records to the host's sink in place of the log (L09, section 8).</summary>
    public PrismRagBuilder UseAuditSink<T>()
        where T : class, IKnowledgeAuditSink => Replace<IKnowledgeAuditSink, T>();

    /// <summary>Runs the strategy <c>agentic</c> with the host's retriever (L08).</summary>
    public PrismRagBuilder UseAgenticRetriever<T>()
        where T : class, IAgenticRetriever => Replace<IAgenticRetriever, T>();

    /// <summary>Runs skills' scripts with the host's runner (L06).</summary>
    public PrismRagBuilder UseSkillScriptRunner<T>()
        where T : class, ISkillScriptRunner => Replace<ISkillScriptRunner, T>();

    internal void Apply(IServiceCollection services)
    {
        foreach (var replace in _replacements)
        {
            replace(services);
        }
    }

    // The host's implementation in place of every registration of the interface, with the lifetime the default had.
    private PrismRagBuilder Replace<TService, TImplementation>()
        where TService : class
        where TImplementation : class, TService
    {
        _replacements.Add(services =>
        {
            var lifetime = services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(TService))?.Lifetime ?? ServiceLifetime.Scoped;
            services.RemoveAll<TService>();
            services.Add(new ServiceDescriptor(typeof(TService), typeof(TImplementation), lifetime));
        });
        return this;
    }
}

/// <summary>What the host chose, for the pipeline.</summary>
internal sealed class PrismRagChoices
{
    public PluginCatalog? Catalog { get; set; }

    public bool Authentication { get; set; }
}
