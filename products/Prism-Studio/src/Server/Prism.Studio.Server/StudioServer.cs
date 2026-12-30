using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.OpenApi;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Server.Runs;

namespace Prism.Studio.Server;

/// <summary>Composes Studio's API (design 08, section 1): the JSON conventions of L09, section 1, problems for every error, the run routes, and
/// the OpenAPI description at <c>/openapi/v1.json</c>.</summary>
public static partial class StudioServer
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
                DeclarePathParameters(document);
                return Task.CompletedTask;
            });
        });
        services.TryAddSingleton<RunRoutes>();
        services.TryAddSingleton<RunListRoutes>();

        // A run by its identifier, in the search of a workspace (L10, section 8).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IWorkspaceSearchSource, RunSearchSource>());
        services.AddEndpointModule<RunEndpoints>();
        services.AddEndpointModule<DraftRunEndpoints>();
        Apps.Management.AppManagementServiceCollectionExtensions.AddPrismStudioAppManagement(services);
        return services;
    }

    /// <summary>Declares every parameter of a path's template on each of its operations, as OpenAPI requires. The workspace of a route is resolved by
    /// the middleware, not bound by its handler, so the framework does not describe it; a client generated from the description needs it.</summary>
    public static void DeclarePathParameters(OpenApiDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (var (template, item) in document.Paths)
        {
            var names = TemplateParameter().Matches(template).Select(m => m.Groups[1].Value).ToList();
            if (names.Count == 0 || item.Operations is null)
            {
                continue;
            }

            foreach (var operation in item.Operations.Values)
            {
                operation.Parameters ??= [];
                var at = 0;
                foreach (var name in names)
                {
                    if (!operation.Parameters.Any(p => p.In == ParameterLocation.Path && p.Name == name))
                    {
                        operation.Parameters.Insert(at, new OpenApiParameter { Name = name, In = ParameterLocation.Path, Required = true, Schema = new OpenApiSchema { Type = JsonSchemaType.String } });
                    }

                    at++;
                }
            }
        }
    }

    [GeneratedRegex(@"\{([^}]+)\}")]
    private static partial Regex TemplateParameter();

    /// <summary>Answers an exception that no route handled as the problem <c>studio.internal</c>, with nothing of the exception in it; a request the
    /// framework could not bind to a route's parameters (a missing query value, a body that is not the route's), which Development throws where
    /// Production answers 400, as <c>studio.validation</c> (T12.5: the isolation suite's sweep of every route found it a 500 in Development). Put it
    /// first in the pipeline.</summary>
    public static IApplicationBuilder UsePrismStudioProblems(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            ExceptionHandler = async context =>
            {
                var error = context.Features.Get<IExceptionHandlerFeature>()?.Error switch
                {
                    Planes.PlaneException plane => plane.Error,
                    BadHttpRequestException { StatusCode: StatusCodes.Status400BadRequest } =>
                        new Error("studio.validation", "The request is not valid: a value the route needs is missing or is not of its type.", ErrorKind.Validation),
                    _ => new Error(ProblemMapping.UnexpectedCode, "An unexpected error occurred.", ErrorKind.Unexpected),
                };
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
