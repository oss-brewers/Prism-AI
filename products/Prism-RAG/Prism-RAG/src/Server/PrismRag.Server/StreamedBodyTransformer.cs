using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Server;

/// <summary>
/// Describes the body of a route that streams it (<see cref="StreamedBodyMetadata"/>): binary, of the media types the
/// route names. The handler reads the request itself, so the description would otherwise show no body at all.
/// </summary>
internal sealed class StreamedBodyTransformer : IOpenApiOperationTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);
        if (operation.RequestBody is not null || context.Description.ActionDescriptor.EndpointMetadata.OfType<StreamedBodyMetadata>().LastOrDefault() is not { } streamed)
        {
            return Task.CompletedTask;
        }

        operation.RequestBody = new OpenApiRequestBody
        {
            Required = true,
            Content = streamed.ContentTypes.ToDictionary(type => type, IOpenApiMediaType (_) => new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } }),
        };
        return Task.CompletedTask;
    }
}
