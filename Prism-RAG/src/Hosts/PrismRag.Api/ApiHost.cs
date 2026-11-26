using System.Diagnostics;
using PrismRag.Identity;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform;
using PrismRag.ServiceDefaults;

namespace PrismRag.Api;

/// <summary>
/// How the API host is put together. It is kept out of <c>Program</c> so that a test can build the same
/// host on a test server and add an endpoint of its own before the pipeline is closed.
/// </summary>
internal static class ApiHost
{
    /// <summary>The name of the API description document, and so the version in its path.</summary>
    public const string OpenApiDocument = "v1";

    /// <summary>Registers the services of the API host.</summary>
    /// <param name="builder">The builder of the host.</param>
    /// <param name="catalog">The compiled-in plugins. When null they are read from the entry assembly.</param>
    public static WebApplicationBuilder AddPrismRagApi(this WebApplicationBuilder builder, PluginCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddServiceDefaults();
        builder.Services.AddPrismRagHost(builder.Configuration, builder.Environment, HostKind.Api, catalog);
        builder.Services.AddIdentityModule(builder.Configuration, builder.Environment);
        builder.Services.AddPlatformModule();
        builder.Services.AddPrismRagApiConventions();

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
        });
        builder.Services.AddOpenApi(OpenApiDocument, options => options.AddDocumentTransformer<PrismRagOpenApiTransformer>());
        return builder;
    }

    /// <summary>Builds the request pipeline and maps the endpoints of the API host.</summary>
    public static WebApplication UsePrismRagApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // The same handler in every environment: an unhandled exception is a problem document, never a stack trace.
        app.UseExceptionHandler(new ExceptionHandlerOptions { SuppressDiagnosticsCallback = _ => false });
        app.UseStatusCodePages();

        // The workspace is resolved from the credential, so authentication comes first, and authorization after it.
        app.UseAuthentication();

        // Rate limits are per credential, so they come after authentication.
        app.UsePrismRagRequestLimits();
        app.UseMiddleware<WorkspaceResolutionMiddleware>();
        app.UseAuthorization();

        app.MapDefaultEndpoints();
        app.MapOpenApi("/openapi/{documentName}.json");
        app.MapPrismRagEndpoints();

        // In a published build the host also serves the web client. Client-side routes are handled by the
        // web client, so any path that is not a file and not under the API returns its entry page.
        // Run from source there is no wwwroot, and the web client is served by its own development server.
        if (File.Exists(Path.Combine(app.Environment.WebRootPath ?? string.Empty, "index.html")))
        {
            app.UseDefaultFiles();
            app.UseStaticFiles();
            app.MapFallbackToFile("index.html");
        }

        return app;
    }
}
