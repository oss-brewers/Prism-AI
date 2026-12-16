using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Testing.ApiHost;

/// <summary>
/// The routes of one module as the host maps them, for a module's own tests: compared with the committed API description,
/// a change of a route, its name or its group is seen where the module is tested, not only in the host's tests.
/// </summary>
public static partial class ModuleRoutes
{
    /// <summary>The module's routes as the host maps them: "GET /api/v1/things/{id} GetThing".</summary>
    /// <param name="host">The running host.</param>
    /// <param name="tag">The tag the module's routes have in the API description, such as <c>Channels</c>.</param>
    public static IReadOnlyList<string> Mapped(ApiTestHost host, string tag) =>
        [.. Of(host, tag).SelectMany(endpoint => Methods(endpoint).Select(method => $"{method} {Template(endpoint)} {Name(endpoint)}")).Order(StringComparer.Ordinal)];

    /// <summary>The module's routes as <c>openapi/v1.json</c> describes them, in the form of <see cref="Mapped"/>.</summary>
    /// <param name="tag">The module's tag.</param>
    public static IReadOnlyList<string> Described(string tag)
    {
        using var description = JsonDocument.Parse(File.ReadAllText(Path.Combine(SolutionRoot(), "openapi", "v1.json")));
        return [.. description.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(operation => (Path: path.Name, Method: operation.Name, Operation: operation.Value)))
            .Where(found => found.Operation.ValueKind == JsonValueKind.Object
                && found.Operation.TryGetProperty("tags", out var tags) && tags.EnumerateArray().Any(candidate => candidate.GetString() == tag))
            .Select(found => $"{found.Method.ToUpperInvariant()} {found.Path} {found.Operation.GetProperty("operationId").GetString()}")
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>What the module's routes write to the audit log: "CreateThing: thing.create of thing".</summary>
    /// <param name="host">The running host.</param>
    /// <param name="tag">The module's tag.</param>
    public static IReadOnlyList<string> Audited(ApiTestHost host, string tag) =>
        [.. Of(host, tag).Where(endpoint => endpoint.Metadata.GetMetadata<AuditedEndpoint>() is not null)
            .Select(endpoint => (Name: Name(endpoint), Audit: endpoint.Metadata.GetMetadata<AuditedEndpoint>()!))
            .Select(found => $"{found.Name}: {found.Audit.Action} of {found.Audit.TargetKind}")
            .Order(StringComparer.Ordinal)];

    private static IEnumerable<RouteEndpoint> Of(ApiTestHost host, string tag)
    {
        ArgumentNullException.ThrowIfNull(host);
        return host.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetOrderedMetadata<ITagsMetadata>().Any(tags => tags.Tags.Contains(tag)));
    }

    private static IReadOnlyList<string> Methods(RouteEndpoint endpoint) => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [];

    private static string? Name(RouteEndpoint endpoint) => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;

    // The path as the description writes it: parameters without their constraints, and no slash at the end.
    private static string Template(RouteEndpoint endpoint) =>
        "/" + ConstraintPattern().Replace(endpoint.RoutePattern.RawText ?? string.Empty, "{$1}").Trim('/');

    private static string SolutionRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new DirectoryNotFoundException("No PrismRag.slnx above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"\{\**([^:}?]+)[^}]*\}")]
    private static partial Regex ConstraintPattern();
}
