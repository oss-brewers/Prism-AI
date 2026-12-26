using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.OpenApi;
using PrismRag.Agents;
using PrismRag.Api.ExternalRetrieval;
using PrismRag.Api.Mcp;
using PrismRag.Api.OpenAICompat;
using PrismRag.Channels;
using PrismRag.Compilation;
using PrismRag.Connectors;
using PrismRag.Conversations;
using PrismRag.Identity;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Localization;
using PrismRag.Infrastructure.Models;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion;
using PrismRag.Knowledge;
using PrismRag.Memory;
using PrismRag.Templates;
using PrismRag.Models;
using PrismRag.Platform;
using PrismRag.Retrieval;
using PrismRag.ServiceDefaults;

namespace PrismRag.Api;

/// <summary>
/// How the API host is put together. It is kept out of <c>Program</c> so that a test can build the same
/// host on a test server and add an endpoint of its own before the pipeline is closed.
/// </summary>
internal static partial class ApiHost
{
    /// <summary>The name of the API description document, and so the version in its path.</summary>
    public const string OpenApiDocument = "v1";

    /// <summary>Registers the services of the API host.</summary>
    /// <param name="builder">The builder of the host.</param>
    /// <param name="catalog">The compiled-in plugins. When null they are read from the entry assembly.</param>
    public static WebApplicationBuilder AddPrismRagApi(this WebApplicationBuilder builder, PluginCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // A container's database and secrets, given as parts and files, as the settings the host reads.
        builder.Configuration.AddDeploymentSettings();

        // Prism-RAG's span and log processors come before the exporters the service defaults add (WP-9.8).
        builder.Services.AddPrismRagTelemetry(builder.Configuration);
        builder.AddServiceDefaults();
        builder.Services.AddPrismRagHost(builder.Configuration, builder.Environment, HostKind.Api, catalog);

        // A request ends with 503 at once while the database does not answer, not after each command's timeout (D-R1-03).
        builder.Services.AddPrismRagDatabaseAvailability();
        builder.Services.AddIdentityModule(builder.Configuration, builder.Environment);
        builder.Services.AddPlatformModule();
        builder.Services.AddModelsModule(builder.Configuration);
        builder.Services.AddPrismRagModelPath(builder.Configuration);
        builder.Services.AddKnowledgeModule(builder.Configuration);
        builder.Services.AddIngestionModule(builder.Configuration);
        builder.Services.AddRetrievalModule(builder.Configuration);
        builder.Services.AddConversationsModule();
        builder.Services.AddAgentsModule(builder.Configuration);
        builder.Services.AddCompilationModule(builder.Configuration);
        builder.Services.AddMemoryModule(builder.Configuration);
        builder.Services.AddTemplatesModule(builder.Configuration);
        builder.Services.AddConnectorsModule(builder.Configuration);
        builder.Services.AddChannelsModule(builder.Configuration);
        builder.Services.AddPrismRagMcpServer(builder.Configuration);
        builder.Services.AddPrismRagApiConventions();
        builder.Services.AddPrismRagWebSecurity(builder.Configuration);
        if (ProxyHeaders.IsConfigured(builder.Configuration))
        {
            ProxyHeaders.Configure(builder.Services, builder.Configuration);
        }

        // A body with a property the request does not have is refused (FR-API-002), not silently ignored.
        builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow);

        builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            // The trace id is what a user quotes and an operator searches for; it is in every problem.
            context.ProblemDetails.Extensions[ProblemMapping.TraceIdExtension] = Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier;

            if (context.Exception is not null)
            {
                // Whatever was thrown, the caller learns the same thing: something went wrong here, and under which trace.
                context.ProblemDetails.Title = ProblemMapping.UnexpectedTitle;
                context.ProblemDetails.Detail = ProblemMapping.UnexpectedDetail;
                context.ProblemDetails.Extensions[ProblemMapping.CodeExtension] = ProblemMapping.UnexpectedCode;
                context.ProblemDetails.Extensions.Remove("exception");
            }

            // The title in the language of the request; the code stays the same in every language (FR-ADM-013).
            ProblemMapping.Localise(context.ProblemDetails, CultureInfo.CurrentUICulture);
        });
        builder.Services.AddOpenApi(OpenApiDocument, options =>
        {
            options.AddDocumentTransformer<PrismRagOpenApiTransformer>();
            options.AddOperationTransformer<AlternateResponseTransformer>();
            options.AddOperationTransformer<PageRequestTransformer>();
            options.AddOperationTransformer<StreamedBodyTransformer>();
            options.AddOperationTransformer<DeprecationTransformer>();
            options.AddSchemaTransformer<StronglyTypedIdSchemaTransformer>();

            // An id is written in place as a string, and any JSON value in place as an unconstrained schema, not as a
            // shared component: a generated client would otherwise make each id, and the JSON value, a class of its own.
            options.CreateSchemaReferenceId = type => StronglyTypedIdSchemaTransformer.IsStronglyTypedId(type.Type) || IsJsonValue(type.Type) ? null : OpenApiOptions.CreateDefaultSchemaReferenceId(type);
        });
        return builder;
    }

    // A JSON value of any shape, such as a canvas or a node type's schema.
    private static bool IsJsonValue(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(System.Text.Json.JsonElement);

    /// <summary>Builds the request pipeline and maps the endpoints of the API host.</summary>
    public static WebApplication UsePrismRagApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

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

        // The workspace is resolved from the credential, so authentication comes first, and authorization after it.
        app.UseAuthentication();

        // Rate limits are per credential, so they come after authentication.
        app.UsePrismRagRequestLimits();
        app.UseMiddleware<WorkspaceResolutionMiddleware>();

        // Concurrency per workspace for inference and uploads needs the workspace, so it comes after its resolution.
        app.UsePrismRagWorkspaceConcurrency();
        app.UseAuthorization();

        app.MapDefaultEndpoints();
        app.MapOpenApi("/openapi/{documentName}.json");
        app.MapPrismRagEndpoints();
        app.MapOpenAICompat();
        app.MapPrismRagMcp(app.Configuration);
        app.MapExternalRetrieval();

        // In a published build the host also serves the web client. Client-side routes are handled by the
        // web client, so any path that is not a file and not under the API returns its entry page.
        // Run from source there is no wwwroot, and the web client is served by its own development server.
        if (StaticClient.IsPresent(app.Environment))
        {
            app.UsePrismRagWebClient();
        }

        return app;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "{Setting} is true: sign-in and API keys are accepted over plain HTTP. Use it only for a deployment reached on this machine; put TLS in front of any other.")]
    private static partial void LogPlainHttp(ILogger logger, string setting);
}
