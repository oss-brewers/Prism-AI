using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Server;

/// <summary>
/// Describes the query parameters of a list's paging (FR-API-003). A route binds them as one <see cref="PageRequest"/>,
/// which the description cannot see into, so a client generated from it could not ask for a page size or the next page.
/// </summary>
internal sealed class PageRequestTransformer : IOpenApiOperationTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);
        // The description leaves out a parameter that binds itself, so the handler's own parameters are looked at.
        var pages = context.Description.ActionDescriptor.EndpointMetadata.OfType<System.Reflection.MethodInfo>()
            .Any(handler => handler.GetParameters().Any(parameter => parameter.ParameterType == typeof(PageRequest)));
        if (!pages)
        {
            return Task.CompletedTask;
        }

        operation.Parameters ??= [];

        Add(operation, "limit", $"How many items a page holds, from 1 to {PageRequest.MaximumLimit}; {PageRequest.DefaultLimit} when not given.", new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32", Minimum = "1", Maximum = PageRequest.MaximumLimit.ToString(System.Globalization.CultureInfo.InvariantCulture), Default = JsonValue.Create(PageRequest.DefaultLimit) });
        Add(operation, "cursor", "The cursor of the next page, as the previous page gave it; the first page when not given.", new OpenApiSchema { Type = JsonSchemaType.String });
        Add(operation, "sort", "The fields to order by, separated by commas, each with `-` before it for descending order.", new OpenApiSchema { Type = JsonSchemaType.String });
        Add(operation, "includeTotal", "Whether the page carries the number of items of the whole list.", new OpenApiSchema { Type = JsonSchemaType.Boolean, Default = JsonValue.Create(false) });
        return Task.CompletedTask;
    }

    // A route that binds a page describes none of these itself: the page is its only paging parameter.
    private static void Add(OpenApiOperation operation, string name, string description, OpenApiSchema schema) =>
        operation.Parameters!.Add(new OpenApiParameter { Name = name, In = ParameterLocation.Query, Description = description, Schema = schema });
}
