using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Server.Runs;

namespace Prism.Studio.Server;

/// <summary>Composes Studio's API (design 08, section 1): the JSON conventions of L09, section 1, problems for every error, the run routes, and
/// the OpenAPI description at <c>/openapi/v1.json</c>.</summary>
public static class StudioServer
{
    /// <summary>The address of the OpenAPI description.</summary>
    public const string DescriptionPath = "/openapi/v1.json";

    /// <summary>Adds the server's services and its run routes.</summary>
    public static IServiceCollection AddPrismStudioServer(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.ConfigureHttpJsonOptions(o => Configure(o.SerializerOptions));
        services.AddProblemDetails();
        services.AddOpenApi("v1", o =>
        {
            // Design 08, section 1: OpenAPI 3.1.
            o.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1;
            o.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "Prism AI Studio";
                document.Info.Version = "v1";
                document.Info.Description = "The API of Prism AI Studio (design 08; L09). Every route of a workspace is under /api/v1/workspaces/{workspace}.";
                document.Servers = [];
                return Task.CompletedTask;
            });
        });
        services.TryAddSingleton<RunRoutes>();
        services.AddEndpointModule<RunEndpoints>();
        return services;
    }

    /// <summary>Answers an exception that no route handled as the problem <c>studio.internal</c>, with nothing of the exception in it. Put it first
    /// in the pipeline.</summary>
    public static IApplicationBuilder UsePrismStudioProblems(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            ExceptionHandler = async context =>
            {
                var error = context.Features.Get<IExceptionHandlerFeature>()?.Error is Planes.PlaneException plane
                    ? plane.Error
                    : new Error(ProblemMapping.UnexpectedCode, "An unexpected error occurred.", ErrorKind.Unexpected);
                await error.ToProblem().ExecuteAsync(context);
            },
        });
    }

    /// <summary>Maps every registered endpoint module and the OpenAPI description.</summary>
    public static IEndpointRouteBuilder MapPrismStudioServer(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPrismStudioEndpoints();
        endpoints.MapOpenApi("/openapi/{documentName}.json");
        return endpoints;
    }

    /// <summary>The JSON of the wire (L09, section 1): camel case, a missing value left out, enumerations as camel-case strings.</summary>
    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
