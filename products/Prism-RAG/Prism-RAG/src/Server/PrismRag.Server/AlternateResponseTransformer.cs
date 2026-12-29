using System.Globalization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Server;

/// <summary>Adds to an operation the second bodies its route declares with <see cref="AlternateResponseMetadata"/>.</summary>
internal sealed class AlternateResponseTransformer : IOpenApiOperationTransformer
{
    /// <inheritdoc />
    public async Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);
        foreach (var alternate in context.Description.ActionDescriptor.EndpointMetadata.OfType<AlternateResponseMetadata>())
        {
            var status = alternate.Status.ToString(CultureInfo.InvariantCulture);
            operation.Responses ??= [];
            if (!operation.Responses.TryGetValue(status, out var found) || found is not OpenApiResponse response)
            {
                response = new OpenApiResponse { Description = "OK" };
                operation.Responses[status] = response;
            }

            response.Content ??= new Dictionary<string, IOpenApiMediaType>();
            // The body is a component of its own, as the bodies the description finds itself are.
            var schema = await context.GetOrCreateSchemaAsync(alternate.Type, null, cancellationToken).ConfigureAwait(false);
            if (context.Document is { } document)
            {
                document.Components ??= new OpenApiComponents();
                document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
                document.Components.Schemas[alternate.Type.Name] = schema;
                response.Content[alternate.ContentType] = new OpenApiMediaType { Schema = new OpenApiSchemaReference(alternate.Type.Name, document) };
            }
            else
            {
                response.Content[alternate.ContentType] = new OpenApiMediaType { Schema = schema };
            }
        }
    }
}
