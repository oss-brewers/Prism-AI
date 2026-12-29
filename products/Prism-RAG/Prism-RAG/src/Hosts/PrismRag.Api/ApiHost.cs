using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Server;
using PrismRag.ServiceDefaults;

namespace PrismRag.Api;

/// <summary>
/// The reference API host (L11, section 2): the service defaults, then Prism-RAG with its plugins and its own
/// authentication, its pipeline, every route group, the MCP server and the published description. It is kept out of
/// <c>Program</c> so that a test can build the same host on a test server and add an endpoint before the pipeline closes.
/// </summary>
internal static class ApiHost
{
    /// <summary>The name of the API description document, and so the version in its path.</summary>
    public const string OpenApiDocument = PrismRagServer.OpenApiDocument;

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
        builder.AddPrismRag(rag => rag.UsePlugins(catalog).UseBearerAndKeyAuthentication());

        // The callers of the releases before still use /api/v1.
        builder.Services.AddPrismRagLegacyRoot();
        return builder;
    }

    /// <summary>Builds the request pipeline and maps the endpoints of the API host.</summary>
    public static WebApplication UsePrismRagApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UsePrismRag();
        app.MapDefaultEndpoints();
        app.MapPrismRagDescription();
        app.MapPrismRag(PrismRagRouteGroups.All);
        app.MapPrismRagMcp();
        return app;
    }
}
