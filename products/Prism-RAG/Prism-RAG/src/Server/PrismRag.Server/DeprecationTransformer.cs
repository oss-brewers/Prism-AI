using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Server;

/// <summary>
/// Marks a deprecated operation in the API description (NFR-COMP-001; WP-9.12): <c>deprecated: true</c>, a sentence with
/// the dates and the successor at the end of its description, and the dates as <c>x-deprecated-since</c> and
/// <c>x-sunset</c>, so that a generated client warns and a reader of the description knows when it goes.
/// </summary>
internal sealed class DeprecationTransformer : IOpenApiOperationTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Description.ActionDescriptor.EndpointMetadata.OfType<ApiDeprecation>().LastOrDefault() is not { } deprecation)
        {
            return Task.CompletedTask;
        }

        operation.Deprecated = true;
        operation.Description = string.IsNullOrEmpty(operation.Description) ? deprecation.Notice : $"{operation.Description}\n\n{deprecation.Notice}";
        operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        operation.Extensions["x-deprecated-since"] = new JsonNodeExtension(JsonValue.Create(deprecation.Since.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
        operation.Extensions["x-sunset"] = new JsonNodeExtension(JsonValue.Create(deprecation.Sunset.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
        if (deprecation.Successor is { } successor)
        {
            operation.Extensions["x-successor"] = new JsonNodeExtension(JsonValue.Create(successor));
        }

        return Task.CompletedTask;
    }
}
