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

    /// <summary>
    /// The routes whose handlers are in a module's assembly, in the form of <see cref="Mapped(ApiTestHost, string)"/> with
    /// their tag after it; those the description leaves out are left out here too. For a module that shares its tags.
    /// </summary>
    /// <param name="host">The running host.</param>
    /// <param name="module">The module's assembly.</param>
    public static IReadOnlyList<string> Mapped(ApiTestHost host, System.Reflection.Assembly module)
    {
        ArgumentNullException.ThrowIfNull(host);
        return [.. host.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<System.Reflection.MethodInfo>()?.DeclaringType?.Assembly == module
                && endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>()?.ExcludeFromDescription is not true)
            .SelectMany(endpoint => Methods(endpoint).Select(method => $"{method} {Template(endpoint)} {Name(endpoint)} [{string.Join(", ", endpoint.Metadata.GetOrderedMetadata<ITagsMetadata>().SelectMany(tags => tags.Tags).Distinct(StringComparer.Ordinal))}]"))
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>Every route <c>openapi/v1.json</c> describes, in the form of <see cref="Mapped(ApiTestHost, System.Reflection.Assembly)"/>.</summary>
    public static IReadOnlyList<string> Described()
    {
        using var description = JsonDocument.Parse(File.ReadAllText(Path.Combine(SolutionRoot(), "openapi", "v1.json")));
        return [.. description.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Where(operation => operation.Value.ValueKind == JsonValueKind.Object && operation.Value.TryGetProperty("operationId", out _))
                .Select(operation => $"{operation.Name.ToUpperInvariant()} {path.Name} {operation.Value.GetProperty("operationId").GetString()} [{string.Join(", ", operation.Value.TryGetProperty("tags", out var tags) ? tags.EnumerateArray().Select(tag => tag.GetString()) : [])}]"))];
    }

    /// <summary>The module's routes as <c>openapi/v1.json</c> describes them, in the form of <see cref="Mapped(ApiTestHost, string)"/>.</summary>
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
