using System.Text.RegularExpressions;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace PrismRag.Server;

/// <summary>
/// Declares the path parameters of a route that its handler does not bind itself, such as the resource of the grant routes,
/// which one handler serves for datasets and memories and reads from the route values. A description that names a path
/// parameter in its path and declares none is invalid: the client generators refuse it.
/// </summary>
internal sealed partial class RouteParameterTransformer : IOpenApiOperationTransformer
{
    /// <inheritdoc />
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Description.RelativePath is not { Length: > 0 } path)
        {
            return Task.CompletedTask;
        }

        foreach (Match match in Parameter().Matches(path))
        {
            var name = match.Groups["name"].Value;
            if ((operation.Parameters ?? []).Any(parameter => parameter.In == ParameterLocation.Path && string.Equals(parameter.Name, name, StringComparison.Ordinal)))
            {
                continue;
            }

            operation.Parameters ??= [];
            var guid = string.Equals(match.Groups["constraint"].Value, "guid", StringComparison.OrdinalIgnoreCase);
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = name,
                In = ParameterLocation.Path,
                Required = true,
                Schema = guid ? new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" } : new OpenApiSchema { Type = JsonSchemaType.String },
            });
        }

        return Task.CompletedTask;
    }

    // A parameter of a route template, with its first constraint: {datasetId} or {memoryId:guid}.
    [GeneratedRegex(@"\{(?<name>[A-Za-z_][A-Za-z0-9_]*)(?::(?<constraint>[A-Za-z]+)[^}]*)?\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Parameter();
}
