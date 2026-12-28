using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Artefacts;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;

namespace Prism.Studio.Publishing.Runtime;

/// <summary>The settings of the runtime's routes, from <c>Prism:Studio:Artefacts</c> (L11, section 1).</summary>
public sealed class RuntimeRouteOptions
{
    /// <summary>The subjects of the runtime hosts that may read published artefacts: a service token's <c>sub</c>.</summary>
    public IList<string> RuntimeHosts { get; } = [];
}

/// <summary>The runtime's routes on the design part (L09, section 7), for a runtime host that is not given access to Studio's schema: a published
/// artefact by its exact reference or by its pinned name, and a blob. A service token of the audience <c>prism-studio</c> is required, its subject
/// must be on <c>Prism:Studio:Artefacts:RuntimeHosts</c>, and its workspace must be the path's, so that a workspace's artefact is never served under
/// another's path. A published artefact never changes and is answered as immutable; a test artefact's answer expires with it. Audit is not taken
/// here: it travels the other way, from the outbox to the runtime host. The routes are not part of Studio's public description.</summary>
public sealed class RuntimeRoutes : IEndpointModule
{
    /// <summary>The prefix of the routes.</summary>
    public const string Prefix = "/api/v1/runtime";

    /// <summary>The audience of the tokens the routes take.</summary>
    public const string Audience = "prism-studio";

    private static readonly string[] Audiences = [Audience];

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var runtime = endpoints.MapGroup(Prefix).ExcludeFromDescription().AllowAnonymous();
        runtime.MapGet("/artefacts/{workspace}/{kind}/{name}/{version}", async (HttpContext context, string workspace, string kind, string name, string version,
                PostgreSqlArtifactReader reader, CancellationToken ct) =>
            await ServeAsync(context, workspace, async ws => kind switch
            {
                "agent" => await reader.FindAsync(ws, new ArtefactRef(ArtefactKind.Agent, name, version), ct),
                "workflow" => await reader.FindAsync(ws, new ArtefactRef(ArtefactKind.Workflow, name, version), ct),
                _ => null,
            }, ct))
            .WithName("GetRuntimeArtefact");
        runtime.MapGet("/artefacts/{workspace}/agent/{name}", async (HttpContext context, string workspace, string name, PostgreSqlArtifactReader reader, CancellationToken ct) =>
                await ServeAsync(context, workspace, async ws => await reader.FindOnlyVersionAsync(ws, name, ct), ct))
            .WithName("GetRuntimePinnedArtefact");
        runtime.MapGet("/blobs/{workspace}/{hash}", async (HttpContext context, string workspace, string hash, PostgreSqlArtifactReader reader, CancellationToken ct) =>
            {
                if (await AuthoriseAsync(context, workspace, ct) is { } refused)
                {
                    return refused;
                }

                var stream = await reader.OpenBlobAsync(new WorkspaceId(workspace), hash, ct);
                return stream is null
                    ? StudioErrors.Create(StudioErrors.NotFound, "The workspace has no such blob.").ToProblem()
                    : Results.Stream(stream, "application/octet-stream");
            })
            .WithName("GetRuntimeBlob");
    }

    private static async Task<IResult> ServeAsync(HttpContext context, string workspace, Func<WorkspaceId, Task<PublishedArtefact?>> read, CancellationToken ct)
    {
        if (await AuthoriseAsync(context, workspace, ct) is { } refused)
        {
            return refused;
        }

        PublishedArtefact? artefact;
        try
        {
            artefact = await read(new WorkspaceId(workspace));
        }
        catch (ArtefactStoreUnavailableException)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnavailable, "The artefact store could not be reached; try again shortly.").ToProblem();
        }

        if (artefact is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "The workspace has no such artefact.").ToProblem();
        }

        var headers = context.Response.Headers;
        headers["X-Content-Hash"] = artefact.ContentHash;
        headers["X-Schema"] = artefact.Schema;
        headers["X-Artefact-Version"] = Uri.EscapeDataString(artefact.Ref.Version);
        if (artefact.DesignVersion is { } design)
        {
            headers["X-Design-Version"] = design.Value.ToString();
        }

        if (artefact.ExpiresAt is { } expires)
        {
            // A test artefact is swept at its expiry: a cache keeps it no longer.
            headers["X-Expires-At"] = expires.ToString("O", CultureInfo.InvariantCulture);
            var left = Math.Max(0, (long)(expires - context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()).TotalSeconds);
            headers.CacheControl = $"private, max-age={left.ToString(CultureInfo.InvariantCulture)}";
        }
        else
        {
            headers.CacheControl = "private, max-age=31536000, immutable";
        }

        return Results.Bytes(artefact.Content.ToArray(), "application/json");
    }

    // The token is verified, its subject must be a configured runtime host, and its workspace the path's.
    private static async Task<IResult?> AuthoriseAsync(HttpContext context, string workspace, CancellationToken ct)
    {
        var header = context.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        var validator = context.RequestServices.GetService<ServiceTokenValidator>();
        if (validator is null || await validator.ValidateAsync(token, Audiences, ct) is not { } verified)
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "The runtime's routes need a service token of a runtime host.").ToProblem();
        }

        var options = context.RequestServices.GetRequiredService<RuntimeRouteOptions>();
        if (!options.RuntimeHosts.Contains(verified.Principal.Subject, StringComparer.Ordinal))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "The caller is not one of the runtime hosts the deployment lists.").ToProblem();
        }

        return !WorkspaceId.TryParse(workspace, out var path) || path != verified.Principal.Workspace
            ? StudioErrors.Create(StudioErrors.AuthForbidden, "The token is not of the workspace the path names.").ToProblem()
            : null;
    }
}

/// <summary>Registers the runtime's routes of the design part.</summary>
public static class RuntimeRoutesServiceCollectionExtensions
{
    /// <summary>Adds the routes and what they read with: the artefact reader on Studio's schema, and the verifier of service tokens by the host's
    /// published keys, for the issuer the design part is.</summary>
    public static IServiceCollection AddPrismStudioRuntimeRoutes(this IServiceCollection services, RuntimeRouteOptions options, string issuer)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton<PostgreSqlArtifactReader>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new ServiceTokenValidator(sp.GetRequiredService<SigningKeyRing>(), issuer, sp.GetRequiredService<TimeProvider>()));
        services.AddEndpointModule<RuntimeRoutes>();
        return services;
    }
}
